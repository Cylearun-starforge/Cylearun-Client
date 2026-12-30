namespace Cylearun.Core.Services;

public sealed record RuleOverlayEntry(string RelativePath, string DisplayName, bool IsCustom = false);

public static class RuleOverlayCatalog
{
    private const string GameOptionsPrefix = @"INI\Game Options\";

    public static IReadOnlyList<RuleOverlayEntry> ScanGameOptions(string gameDirectory)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) return Array.Empty<RuleOverlayEntry>();
        try
        {
            var root = new DirectoryInfo(Path.GetFullPath(gameDirectory));
            if (!root.Exists || IsLink(root)) return Array.Empty<RuleOverlayEntry>();
            var ini = new DirectoryInfo(Path.Combine(root.FullName, "INI"));
            if (!ini.Exists || IsLink(ini)) return Array.Empty<RuleOverlayEntry>();
            var options = new DirectoryInfo(Path.Combine(ini.FullName, "Game Options"));
            if (!options.Exists || IsLink(options)) return Array.Empty<RuleOverlayEntry>();

            var items = new List<RuleOverlayEntry>();
            ScanDirectory(root.FullName, options.FullName, options, items);
            items.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath));
            return items;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Array.Empty<RuleOverlayEntry>();
        }
    }

    public static RuleOverlayEntry ResolveUnderRoot(string gameDirectory, string filePath)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory) || string.IsNullOrWhiteSpace(filePath))
            throw new InvalidOperationException("请先设置游戏目录并选择有效的 .ini 规则文件。");

        string fullRoot = Path.GetFullPath(gameDirectory);
        var rootInfo = new DirectoryInfo(fullRoot);
        if (!rootInfo.Exists || IsLink(rootInfo))
            throw new InvalidOperationException("游戏根目录无效或包含目录联接。");

        string candidate;
        try
        {
            candidate = Path.IsPathRooted(filePath)
                ? Path.GetFullPath(filePath)
                : Path.GetFullPath(Path.Combine(fullRoot, filePath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidOperationException("规则文件路径无效。", ex);
        }

        string relative = Path.GetRelativePath(fullRoot, candidate);
        if (Path.IsPathRooted(relative) || relative == "." ||
            relative.Equals("..", StringComparison.Ordinal) ||
            relative.StartsWith(@"..\", StringComparison.Ordinal) ||
            relative.StartsWith("../", StringComparison.Ordinal) ||
            !relative.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅支持挂载游戏根目录内的 .ini 规则文件。");

        var parts = relative.Split('/', '\\');
        if (parts.Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ') ||
                           p.Contains(':') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidOperationException("仅支持挂载游戏根目录内的 .ini 规则文件。");

        string current = fullRoot;
        foreach (string part in parts)
        {
            current = Path.Combine(current, part);
            if ((Directory.Exists(current) || File.Exists(current)) &&
                File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("规则文件路径不能包含符号链接或目录联接。");
        }

        if (!File.Exists(current))
            throw new InvalidOperationException("所选规则文件不存在。");

        string normalized = string.Join('\\', parts);
        if (normalized.StartsWith(GameOptionsPrefix, StringComparison.OrdinalIgnoreCase) &&
            normalized.Length > GameOptionsPrefix.Length)
            return new RuleOverlayEntry(normalized, normalized[GameOptionsPrefix.Length..], IsCustom: false);

        return new RuleOverlayEntry(normalized, normalized, IsCustom: true);
    }

    private static void ScanDirectory(string rootPath, string optionsPath, DirectoryInfo directory, List<RuleOverlayEntry> items)
    {
        foreach (var file in directory.EnumerateFiles("*.ini"))
        {
            if (IsLink(file) || !file.Name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) continue;
            string relRoot = Path.GetRelativePath(rootPath, file.FullName).Replace('/', '\\');
            string relOptions = Path.GetRelativePath(optionsPath, file.FullName).Replace('/', '\\');
            items.Add(new RuleOverlayEntry(relRoot, relOptions, IsCustom: false));
        }
        foreach (var sub in directory.EnumerateDirectories())
        {
            if (IsLink(sub)) continue;
            ScanDirectory(rootPath, optionsPath, sub, items);
        }
    }

    private static bool IsLink(FileSystemInfo entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
}
