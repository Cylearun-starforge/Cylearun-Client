using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Cylearun.Core.Services;

// Signed TOML comments remain readable by older full-package clients with a strict schema.
internal sealed record UpdateFile(string Path, long Offset, long CompressedBytes, int Method, long Bytes, string Sha256)
{
    public static IReadOnlyList<UpdateFile> Parse(string text, long archiveLength)
    {
        const long maxExpanded = 32L << 30;
        var files = new List<UpdateFile>();
        long end = 0, total = 0;
        using var reader = new StringReader(text);
        while (reader.ReadLine() is string line)
        {
            if (!line.StartsWith("# CYFILE1", StringComparison.Ordinal)) continue;
            string[] fields = line.Split(' ');
            static long Size(string field) => long.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out long value)
                ? value : throw new InvalidDataException("文件清单数值无效。");
            if (fields.Length != 8 || fields[1] != "CYFILE1" || fields[4] is not ("0" or "8") ||
                fields[6].Length != 64 || !fields[6].All(Uri.IsHexDigit))
                throw new InvalidDataException("文件清单格式无效。");
            var file = new UpdateFile(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(fields[7])),
                Size(fields[2]), Size(fields[3]), fields[4] == "0" ? 0 : 8, Size(fields[5]), fields[6]);
            if (archiveLength <= 0 || file.Offset < end || file.Offset > archiveLength - file.CompressedBytes ||
                (files.Count > 0 && files[^1].Offset == file.Offset) ||
                file.Bytes > (8L << 30) || file.Bytes > maxExpanded - total ||
                (file.Method == 0 ? file.CompressedBytes != file.Bytes : file.CompressedBytes == 0) ||
                string.IsNullOrEmpty(file.Path))
                throw new InvalidDataException("文件清单范围、大小或名称错误。");
            total += file.Bytes;
            end = file.Offset + file.CompressedBytes;
            files.Add(file);
        }
        if (files.Count != 0) ComponentInstaller.ValidateLauncherPaths(files.Select(f => f.Path));
        return files;
    }

    public bool Matches(string absolutePath)
    {
        if (!File.Exists(absolutePath)) return false;
        using var stream = File.OpenRead(absolutePath);
        using var sha = SHA256.Create();
        return stream.Length == Bytes && Convert.ToHexString(sha.ComputeHash(stream)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public void Extract(string compressedPath, Stream output)
    {
        using var source = File.OpenRead(compressedPath);
        if (source.Length != CompressedBytes) throw new InvalidDataException("下载文件长度不符。");
        using var inflater = Method == 8 ? new DeflateStream(source, CompressionMode.Decompress, leaveOpen: true) : null;
        Stream input = inflater ?? (Stream)source;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long count = 0;
        int n;
        while ((n = input.Read(buffer)) > 0)
        {
            count += n;
            if (count > Bytes) throw new InvalidDataException("解压文件超过清单大小。");
            hash.AppendData(buffer, 0, n);
            output.Write(buffer, 0, n);
        }
        if (count != Bytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"文件校验失败：{Path}");
    }
}
