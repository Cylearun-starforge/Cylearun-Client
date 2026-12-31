namespace Cylearun.Core.Services;

internal static class GamePathGuard
{
    private static readonly char[] InvalidSegmentCharacters = { '<', '>', ':', '"', '|', '?', '*' };

    public static string EnsureCleanDirectoryAncestry(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            throw new InvalidDataException("游戏目录路径不能为空。");

        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"未找到目录：{full}");

        for (DirectoryInfo? current = new DirectoryInfo(full); current != null; current = current.Parent)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"拒绝访问重解析点或链接目录：{current.FullName}");
        }

        return full;
    }

    public static string ResolveSafeChildPath(string rootDirectory, string relativePath,
        bool singleFileNameOnly = false, bool expectDirectory = false)
    {
        string cleanRoot = EnsureCleanDirectoryAncestry(rootDirectory);
        if (string.IsNullOrWhiteSpace(relativePath))
            throw new InvalidDataException("相对路径不能为空。");

        string trimmed = relativePath.Trim();
        if (Path.IsPathRooted(trimmed) ||
            Path.IsPathFullyQualified(trimmed) ||
            trimmed.Contains(':') ||
            trimmed.StartsWith('\\') ||
            trimmed.StartsWith('/'))
        {
            throw new InvalidDataException($"拒绝越界或绝对路径：{relativePath}");
        }

        string[] segments = trimmed.Replace('\\', '/').Split('/');
        if (singleFileNameOnly && segments.Length != 1)
            throw new InvalidDataException($"仅允许根目录单文件名：{relativePath}");

        foreach (string seg in segments)
        {
            if (seg.Length == 0 ||
                seg is "." or ".." ||
                seg.EndsWith('.') ||
                seg.EndsWith(' ') ||
                seg.IndexOfAny(InvalidSegmentCharacters) >= 0 ||
                seg.Any(c => c < ' '))
            {
                throw new InvalidDataException($"拒绝非法或越界路径段：{relativePath}");
            }
        }

        string current = cleanRoot;
        for (int i = 0; i < segments.Length; i++)
        {
            current = Path.Combine(current, segments[i]);
            bool isLast = i == segments.Length - 1;
            if (!TryGetAttributes(current, out var attrs))
                continue;

            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"拒绝访问重解析点或链接路径：{relativePath}");

            bool isDir = (attrs & FileAttributes.Directory) != 0;
            if (!isLast && !isDir)
                throw new InvalidDataException($"路径中间段不是文件夹：{relativePath}");
            if (isLast && expectDirectory != isDir)
                throw new InvalidDataException($"目标路径类型冲突：{relativePath}");
        }

        string fullResolved = Path.GetFullPath(current);
        if (!fullResolved.StartsWith(cleanRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"路径越出根目录范围：{relativePath}");

        return fullResolved;
    }

    public static string ResolveExistingResourceFile(string resourcesRoot, string relativePath)
    {
        string exact = ResolveSafeChildPath(resourcesRoot, relativePath);
        if (File.Exists(exact))
            return exact;

        string? parent = Path.GetDirectoryName(exact);
        string fileName = Path.GetFileName(exact);
        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
        {
            foreach (string candidate in Directory.EnumerateFiles(parent))
            {
                if (!Path.GetFileName(candidate).Equals(fileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (TryGetAttributes(candidate, out var attrs) && (attrs & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"拒绝访问重解析点资源文件：{relativePath}");
                return candidate;
            }
        }

        return exact;
    }

    public static void SafeDeleteFileIfExists(string rootDirectory, string singleFileName)
    {
        string target = ResolveSafeChildPath(rootDirectory, singleFileName, singleFileNameOnly: true);
        if (!TryGetAttributes(target, out var attrs))
            return;

        if ((attrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(target, attrs & ~FileAttributes.ReadOnly);

        File.Delete(target);
    }

    public static bool SafeCopyFile(string sourceFullPath, string rootDirectory, string targetSingleFileName, bool overwrite)
    {
        if (!TryGetAttributes(sourceFullPath, out var srcAttrs) || (srcAttrs & FileAttributes.Directory) != 0)
            throw new FileNotFoundException($"未找到源文件：{sourceFullPath}", sourceFullPath);
        if ((srcAttrs & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"拒绝复制重解析点源文件：{sourceFullPath}");

        string target = ResolveSafeChildPath(rootDirectory, targetSingleFileName, singleFileNameOnly: true);
        if (TryGetAttributes(target, out var dstAttrs))
        {
            if (!overwrite)
                return false;
            if ((dstAttrs & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(target, dstAttrs & ~FileAttributes.ReadOnly);
        }

        File.Copy(sourceFullPath, target, overwrite);
        if (TryGetAttributes(target, out var copiedAttrs) && (copiedAttrs & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(target, copiedAttrs & ~FileAttributes.ReadOnly);
        return true;
    }

    public static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            attributes = default;
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            attributes = default;
            return false;
        }
    }
}
