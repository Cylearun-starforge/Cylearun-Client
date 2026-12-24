using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Cylearun.Core.Security;

namespace Cylearun.Core.Services;

public sealed record AssetPackFile(string RelativePath, long Length, string Sha256);

public sealed class AssetPackPreview
{
    internal AssetPackPreview(string root, List<AssetPackFile> files)
    {
        Root = root;
        Files = files.AsReadOnly();
        TotalBytes = files.Sum(file => file.Length);
    }

    public string Root { get; }
    public IReadOnlyList<AssetPackFile> Files { get; }
    public long TotalBytes { get; }
}

public static partial class AssetPackService
{
    private const int MaxFiles = 4096;
    private const int MaxAssetBytes = 64 * 1024 * 1024;
    private const int MaxPathChars = 32767;

    private static readonly HashSet<string> AssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico",
        ".ttf", ".otf", ".map", ".yrm", ".mpr", ".wav", ".ogg", ".mp3", ".flac"
    };

    public static AssetPackPreview Inspect(string assetsDirectory) => Scan(assetsDirectory, null);

    private static AssetPackPreview Scan(string assetsDirectory, Dictionary<string, byte[]>? entries)
    {
        var root = new DirectoryInfo(Path.TrimEndingDirectorySeparator(LocalPath(assetsDirectory)));
        if (!root.Name.Equals("Assets", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择名为 Assets 的文件夹，不要选择游戏根目录。");
        EnsureDirectPath(root);
        if ((root.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
            throw new InvalidDataException("不能打包隐藏或系统文件夹，请重新选择 Assets。");
        var files = new List<AssetPackFile>();
        long total = 0;
        long pathBytes = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
        {
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                string relative = Path.GetRelativePath(root.FullName, item.FullName).Replace('\\', '/');
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"「{relative}」是链接。请移出链接，只保留原始文件。");
                if (item.Name.StartsWith('.') || item.Name.Trim() != item.Name ||
                    (item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                    throw new InvalidDataException($"请移出隐藏、系统或名称不规范的项目「{relative}」。");

                if (item is DirectoryInfo directory)
                {
                    pending.Push(directory);
                    continue;
                }
                if (!AssetExtensions.Contains(item.Extension))
                    throw new InvalidDataException($"请移出「{relative}」。仅支持图片、字体、地图和音频。");

                if (files.Count == MaxFiles)
                    throw new InvalidDataException("文件超过 4096 个。请分成多个资源包。");

                using var file = OpenAsset(item.FullName, relative);
                if (OperatingSystem.IsWindows() &&
                    (!GetFileInformationByHandle(file.SafeFileHandle, out var info) || info.NumberOfLinks != 1))
                    throw new InvalidDataException($"无法确认「{relative}」是独立文件。请使用副本，移出硬链接。");
                long length = file.Length;
                if (length > MaxAssetBytes)
                    throw new InvalidDataException($"单个文件超过 64 MiB。请压缩或替换「{relative}」后重新扫描。");
                if (length > MaxAssetBytes - total)
                {
                    var largest = files.MaxBy(f => f.Length);
                    string candidate = largest != null && largest.Length > length ? largest.RelativePath : relative;
                    throw new InvalidDataException($"资源总量超过 64 MiB。请拆成多个包，可先单独打包「{candidate}」。");
                }
                total += length;
                pathBytes += Encoding.UTF8.GetByteCount(relative);
                if (relative.Length > MaxPathChars || pathBytes + total > MaxPackageBytes)
                    throw new InvalidDataException("素材和路径合计过大。请缩短文件夹名称，或分成多个资源包。");
                using var reader = new BinaryReader(file);
                byte[] bytes = reader.ReadBytes((int)length);
                if (bytes.LongLength != length)
                    throw new InvalidDataException($"无法读取完整文件「{relative}」，请重新扫描。");
                files.Add(new AssetPackFile(relative, length, Convert.ToHexString(SHA256.HashData(bytes))));
                entries?.Add(relative, bytes);
            }
        }
        if (files.Count == 0)
            throw new InvalidDataException("Assets 里没有资源。请先放入图片、字体、地图或音频。");
        files.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));
        return new AssetPackPreview(root.FullName, files);
    }

    private static FileStream OpenAsset(string path, string relative)
    {
        try { return File.OpenRead(path); }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException)
        {
            throw new InvalidDataException($"无法读取「{relative}」。请关闭占用它的程序或检查访问权限。", error);
        }
    }

    public static string ValidateDestination(AssetPackPreview preview, string destination)
    {
        string path = LocalPath(destination);
        if (!Path.GetExtension(path).Equals(".cypak", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)) ||
            Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("请填写文件名，并使用 .cypak 扩展名。");
        if (File.Exists(path) || Directory.Exists(path))
            throw new InvalidDataException("已有同名文件或文件夹。请换个名字，原文件会保留。");
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        EnsureDirectPath(directory);
        if (path.StartsWith(preview.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请保存到 Assets 以外的文件夹，以免下次重复打包。");
        return path;
    }

    public static long Create(AssetPackPreview preview, string destination, string passphrase, string confirmation)
    {
        if (string.IsNullOrWhiteSpace(passphrase))
            throw new InvalidDataException("请填写口令，不能只用空格。");
        if (passphrase != confirmation)
            throw new InvalidDataException("两次输入的口令不同，请重新确认。");

        destination = ValidateDestination(preview, destination);
        var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var current = Scan(preview.Root, entries);
        if (!preview.Files.SequenceEqual(current.Files))
            throw new InvalidDataException("文件清单或内容已经改变。请重新扫描并确认清单。");
        byte[] archive = CyPackArchive.Pack(entries, passphrase);

        // Verify the file under the same limits used by the viewer, including the encoded index.
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        bool created = false;
        try
        {
            CyPackArchive verified;
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                output.Write(archive);
                output.Position = 0;
                using var reader = new BinaryReader(output);
                verified = OpenForPreview(reader.ReadBytes(archive.Length), passphrase);
            }

            if (verified.EntryNames.Count != entries.Count || entries.Any(pair =>
                    !verified.TryGetEntry(pair.Key, out var bytes) || !bytes.AsSpan().SequenceEqual(pair.Value)))
                throw new InvalidDataException("打包后核对内容失败。请检查文件后重试。");

            File.Move(temporary, destination);
            created = false;
            return archive.LongLength;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    private static string LocalPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows() &&
            (full.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(full).DriveType == DriveType.Network))
            throw new InvalidDataException("请选择本机硬盘或移动磁盘上的普通文件夹。");
        return full;
    }

    private static void EnsureDirectPath(DirectoryInfo directory)
    {
        for (DirectoryInfo? current = directory; current != null; current = current.Parent)
        {
            if (!current.Exists)
                throw new DirectoryNotFoundException("文件夹不存在或无法访问，请重新选择。");
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"「{current.Name}」是链接。请选择原始文件夹。");
        }
    }

    // BY_HANDLE_FILE_INFORMATION, including nNumberOfLinks (unlike FileAttributes).
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint VolumeSerial, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
