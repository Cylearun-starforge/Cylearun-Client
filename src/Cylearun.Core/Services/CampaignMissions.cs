using System.Security.Cryptography;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed record CampaignMission(string Code, string Group, string Chapter, string Title,
    string Briefing, string Scenario, int Side, bool AlwaysNormal, string Problem)
{
    public bool Available => Problem.Length == 0;
    internal bool IsLightCone { get; init; }
    internal string SourcePath { get; init; } = "";
    internal string Digest { get; init; } = "";
}

public static class CampaignMissions
{
    public static IReadOnlyList<CampaignMission> Read(string gameDirectory) => Read(gameDirectory, null);

    private static IReadOnlyList<CampaignMission> Read(string gameDirectory, string? onlyCode)
    {
        if (string.IsNullOrWhiteSpace(gameDirectory)) return Array.Empty<CampaignMission>();
        try
        {
            var root = new DirectoryInfo(gameDirectory);
            bool lightCone = SettingsService.IsLightCone(root.FullName);
            var ini = new FileInfo(Path.Combine(root.FullName, "INI", lightCone ? "BattleLC.ini" : "BattleCY.ini"));
            if (!ini.Exists || ini.Length is 0 or > 2_097_152 || IsLink(root) || IsLink(ini.Directory!) || IsLink(ini))
                return Array.Empty<CampaignMission>();
            var catalog = IniDocument.LoadFile(ini.FullName);
            var index = catalog.GetSection("Battles");
            if (index == null) return Array.Empty<CampaignMission>();

            // Resolve scenarios only from direct children found on disk, never by opening an INI path.
            var maps = new DirectoryInfo(Path.Combine(root.FullName, "Maps"));
            var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
            if (lightCone)
                foreach (var map in root.EnumerateFiles("*.map"))
                    if (!IsLink(map)) files.TryAdd(map.Name, map);
            if (maps.Exists && !IsLink(maps))
            {
                foreach (var map in maps.EnumerateFiles("*.map"))
                    if (!IsLink(map)) files.TryAdd(@"Maps\" + map.Name, map);
#if DEBUG || DEVELOPER
                var testMaps = new DirectoryInfo(Path.Combine(maps.FullName, "Test"));
                if (testMaps.Exists && !IsLink(testMaps))
                    foreach (var map in testMaps.EnumerateFiles("*.map"))
                        if (!IsLink(map)) files.TryAdd(@"Maps\Test\" + map.Name, map);
#endif
            }

            var entries = new List<CampaignMission>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string group = "", chapter = "";
            int category = 0;
            foreach (var (_, code) in index.Entries)
            {
                var section = catalog.GetSection(code);
                if (section == null || !seen.Add(code)) continue;
                var title = section.Get("Description");
                var scenario = section.Get("Scenario");
                var side = catalog.GetInt(code, "Side", -1);
                if (scenario.Length == 0)
                {
                    group = code.ToUpperInvariant();
                    chapter = title.Trim('—', ' ');
                    category = side;
                    continue;
                }
                if (chapter.Length == 0 || title.Length == 0) continue;
                // LC's prequel headings both say Side=0, while the YR missions use Side=2.
                if (lightCone)
                {
#if DEBUG || DEVELOPER
                    if (side is < 0 or > 2) continue;
#else
                    if (group == "TEXT_TEST" || side is < 0 or > 2) continue;
#endif
                }
#if DEBUG || DEVELOPER
                else if (group == "TEXT_TEST")
                {
                    if (side is < 0 or > 2) continue;
                }
#endif
                else if (side is not (1 or 2) || side != category) continue;
                if (onlyCode != null && !string.Equals(onlyCode, code, StringComparison.OrdinalIgnoreCase)) continue;
                files.TryGetValue(scenario.Replace('/', '\\'), out var file);
                var (problem, digest) = Inspect(file, lightCone);
                entries.Add(new CampaignMission(code.ToUpperInvariant(), group, chapter, title,
                    section.Get("LongDescription").Replace('@', '\n'), scenario, side,
                    catalog.GetBool(code, "PlayerAlwaysOnNormalDifficulty"), problem)
                    { SourcePath = file?.FullName ?? "", Digest = digest, IsLightCone = lightCone });
            }
            return entries;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Array.Empty<CampaignMission>();
        }
    }

    private static bool IsLink(FileSystemInfo entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

    private static (string Problem, string Digest) Inspect(FileInfo? file, bool lightCone)
    {
        if (file == null) return (lightCone ? "未找到独立关卡地图" : "关卡文件未安装", "");
        if (file.Name.StartsWith("demo", StringComparison.OrdinalIgnoreCase)) return ("演示地图，待确认", "");
        try
        {
            using var stream = file.OpenRead();
            if (stream.Length is 0 or > 16 * 1024 * 1024) return ("关卡文件大小异常", "");
            var map = IniDocument.LoadFile(file.FullName, new[] { "Basic" });
            if (map.GetValue("Basic", "MultiplayerOnly").ToLowerInvariant() is not ("0" or "no" or "false"))
                return ("非单人关卡或文件无效", "");
            using var sha = SHA256.Create();
            return ("", Convert.ToHexString(sha.ComputeHash(stream)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ("无法读取关卡", "");
        }
    }

    internal static FileStream OpenCurrent(string root, CampaignMission mission)
    {
        const string changed = "战役目录或地图已变更，请返回战役列表重新选择。";
        if (!mission.Available || !Read(root, mission.Code).Contains(mission))
            throw new InvalidOperationException(changed);
        var source = File.OpenRead(mission.SourcePath);
        try
        {
            using var sha = SHA256.Create();
            if (source.Length > 16 * 1024 * 1024 ||
                Convert.ToHexString(sha.ComputeHash(source)) != mission.Digest)
                throw new InvalidOperationException(changed);
            return source;
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    internal static IniDocument BuildSpawn(CampaignMission mission, CampaignDifficulty difficulty, int speed, int height)
    {
        if (difficulty is < CampaignDifficulty.Easy or > CampaignDifficulty.Hard)
            throw new ArgumentOutOfRangeException(nameof(difficulty));
        var spawn = new IniDocument();
        var size = height < 480 ? 400 : height < 600 ? 480 : 600;
        spawn.SetValue("Settings", "Scenario", mission.Scenario);
        spawn.SetValue("Settings", "GameSpeed", Math.Clamp(speed, 1, 6));
        spawn.SetValue("Settings", "Firestorm", false);
        spawn.SetValue("Settings", "CustomLoadScreen", $"Resources/l{size}s{mission.Side}1.pcx");
        spawn.SetValue("Settings", "IsSinglePlayer", true);
        if (!mission.IsLightCone) spawn.SetValue("Settings", "SidebarHack", "True");
        spawn.SetValue("Settings", "Side", mission.Side);
        spawn.SetValue("Settings", "BuildOffAlly", false);
        spawn.SetValue("Settings", "DifficultyModeHuman", mission.AlwaysNormal ? 1 : (int)difficulty);
        spawn.SetValue("Settings", "DifficultyModeComputer", 2 - (int)difficulty);
        return spawn;
    }
}
