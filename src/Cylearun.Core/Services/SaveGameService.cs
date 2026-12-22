using System.Text;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed class SaveGameService
{
    public IReadOnlyList<SaveGameInfo> LoadSaves(string gameDirectory)
    {
        var list = new List<SaveGameInfo>();
        if (string.IsNullOrWhiteSpace(gameDirectory) || !Directory.Exists(gameDirectory))
            return list;

        var searchDirs = new[]
        {
            Path.Combine(gameDirectory, "Saved Games"),
            gameDirectory
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in searchDirs)
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir, "*.SAV", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                var fi = new FileInfo(file);
                if (!seen.Add(fi.Name)) continue;
                list.Add(new SaveGameInfo
                {
                    FileName = fi.Name,
                    FullPath = fi.FullName,
                    DisplayTitle = TryReadSaveTitle(fi.FullName) ?? Path.GetFileNameWithoutExtension(fi.Name),
                    LastModified = fi.LastWriteTime,
                    FileSizeBytes = fi.Length
                });
            }
        }

        return list.OrderByDescending(s => s.LastModified).ToList();
    }

    private static string? TryReadSaveTitle(string filePath)
    {
        try
        {
            // Westwood YR .SAV files start with a compound header; scan first 512 bytes for UTF-16LE readable label
            using var fs = File.OpenRead(filePath);
            var buf = new byte[Math.Min(512, fs.Length)];
            int read = fs.Read(buf, 0, buf.Length);
            if (read < 16) return null;

            var sb = new StringBuilder();
            for (int i = 0; i + 1 < read; i += 2)
            {
                char ch = BitConverter.ToChar(buf, i);
                if ((ch >= 0x4E00 && ch <= 0x9FFF) || (ch >= 0x20 && ch <= 0x7E))
                {
                    sb.Append(ch);
                }
                else if (sb.Length >= 4)
                {
                    break;
                }
                else
                {
                    sb.Clear();
                }
            }

            var text = sb.ToString().Trim();
            return text.Length >= 4 ? text : null;
        }
        catch
        {
            return null;
        }
    }
}
