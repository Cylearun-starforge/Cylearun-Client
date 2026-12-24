using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed class SaveGameService
{
    private SaveGameInfo? _selection;
    private byte[]? _selectionHash;

    public void TrackSelection(SaveGameInfo? selected)
    {
        _selection = selected;
        _selectionHash = selected == null ? null : TryHashSave(selected.FullPath);
    }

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
            FileSystemInfo[] entries;
            try
            {
                var attributes = File.GetAttributes(dir);
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) break;
                entries = new DirectoryInfo(dir).GetFileSystemInfos("*.SAV", new EnumerationOptions
                {
                    MatchCasing = MatchCasing.CaseInsensitive,
                    IgnoreInaccessible = false,
                    AttributesToSkip = 0
                });
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // If the preferred directory cannot be inspected, any root save might be shadowed.
                break;
            }

            foreach (var entry in entries)
            {
                // Even a rejected entry shadows the same name in the game root.
                if (!seen.Add(entry.Name) || entry is not FileInfo fi ||
                    fi.Attributes.HasFlag(FileAttributes.ReparsePoint) || fi.Length == 0) continue;
                string? title = TryReadSaveTitle(fi);
                if (title == null) continue;
                list.Add(new SaveGameInfo
                {
                    FileName = fi.Name,
                    FullPath = fi.FullName,
                    DisplayTitle = title,
                    LastModified = fi.LastWriteTime,
                    FileSizeBytes = fi.Length
                });
            }
        }

        return list.OrderByDescending(s => s.LastModified).ToList();
    }

    // The engine receives a filename only. A new higher-priority save can shadow the old selection.
    public bool IsCurrent(string gameDirectory, SaveGameInfo selected)
    {
        var current = LoadSaves(gameDirectory).FirstOrDefault(s =>
            string.Equals(s.FileName, selected.FileName, StringComparison.OrdinalIgnoreCase));
        if (current == null || current.FullPath != selected.FullPath ||
            current.LastModified != selected.LastModified || current.FileSizeBytes != selected.FileSizeBytes)
            return false;

        return _selection == null || (ReferenceEquals(selected, _selection) && _selectionHash != null &&
            TryHashSave(current.FullPath) is { } hash && _selectionHash.SequenceEqual(hash));
    }

    // Read the whole file only for the selected save, never for every item in the list.
    private static byte[]? TryHashSave(string path)
    {
        try
        {
            if (Path.GetDirectoryName(path) is not { } folder ||
                File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint) ||
                File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            using var stream = File.OpenRead(path);
            using var sha256 = SHA256.Create();
            return sha256.ComputeHash(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or CryptographicException)
        {
            return null;
        }
    }

    private static string? TryReadSaveTitle(FileInfo file)
    {
        try
        {
            // Westwood YR .SAV files start with a compound header; scan first 512 bytes for UTF-16LE readable label
            using var fs = file.OpenRead();
            string fallback = Path.GetFileNameWithoutExtension(file.Name);
            var buf = new byte[Math.Min(512, fs.Length)];
            int read = fs.Read(buf, 0, buf.Length);
            if (read < 16) return fallback;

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
            return text.Length >= 4 ? text : fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
