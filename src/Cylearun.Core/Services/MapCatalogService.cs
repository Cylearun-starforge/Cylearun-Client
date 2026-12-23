using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed class MapCatalogService
{
    private const string TraditionalMode = "标准对决-传统";
    private static readonly string[] MapSections = { "Header", "Basic" };

    private static readonly Dictionary<string, string> KnownDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["围困之都"] = "城市街区与多座桥梁交错的经典 1-4 人战区。掌控中央商业区油井与建筑掩体是奠定胜局的关键。",
        ["冰天雪地"] = "红警社区最具代表性的 8 人极地对战地图。外围富矿与宽阔冰原为多线装甲推进提供了广阔舞台。",
        ["埃及之旅"] = "以金字塔与尼罗河谷为背景的对称战区，适合高节奏的步兵与载具协同扩张。",
        ["白令海峡"] = "高寒海峡地形将地图分隔为多个岛屿与半岛，海陆空协同打击至关重要。",
        ["北极圈"] = "经典环形岛屿地图，狭窄通道极易形成重装对峙，空军与超武往往成为破局点。",
        ["标准锦标赛-A"] = "面向天梯与赛事优化的均衡 1v1/2v2 竞技地图，开矿节奏紧凑、地形公平对称。",
        ["重返巴黎"] = "围绕城市广场与铁塔展开的巷战地图，适合擅长步兵驻防与精准突击的指挥官。",
        ["猪猡湾"] = "热带海湾与浅滩地形，提供多条侧翼绕后路线，考验多线侦察与防骚扰能力。",
        ["黄金国"] = "富饶的矿脉资源使该地图节奏极快，适合体验大规模重型科技集群决战。",
        ["美国小镇"] = "开阔公路与密集民居构成的典型遭遇战地图，前期抢占中心枢纽极为关键。"
    };

    public IReadOnlyList<GameMapInfo> LoadSkirmishMaps(string gameDirectory)
    {
        if (!Directory.Exists(gameDirectory)) return Array.Empty<GameMapInfo>();

        IniDocument catalog;
        string[] files;
        try
        {
            catalog = IniDocument.LoadFile(Path.Combine(gameDirectory, "INI", "CylearunMaps.ini"));
            files = Directory.GetFiles(Path.Combine(gameDirectory, "Maps", "Battle"), "*.map",
                new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<GameMapInfo>();
        }

        var indexed = catalog.GetSection("MultiMaps")?.Entries
            .Select(entry => entry.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (indexed == null) return Array.Empty<GameMapInfo>();

        var maps = new List<GameMapInfo>();
        // Resolve catalog keys from real files. Never use an INI value as a path.
        foreach (var file in files)
        {
            var key = @"Maps\Battle\" + Path.GetFileNameWithoutExtension(file);
            if (!indexed.Contains(key)) continue;
            var modes = catalog.GetValue(key, "GameModes").Split(',', StringSplitOptions.TrimEntries);
            if (!modes.Contains(TraditionalMode)) continue;

            var map = TryParseMapFile(file, false, catalog.GetSection(key));
            if (map != null) maps.Add(map);
        }
        return OrderForDisplay(maps);
    }

    public IReadOnlyList<GameMapInfo> LoadMaps(IEnumerable<string> searchDirectories)
    {
        EncodingInitializer.EnsureRegistered();
        var results = new List<GameMapInfo>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawDir in searchDirectories)
        {
            if (string.IsNullOrWhiteSpace(rawDir) || !Directory.Exists(rawDir))
                continue;

            IEnumerable<string> mapFiles;
            try
            {
                mapFiles = Directory.EnumerateFiles(rawDir, "*.map", SearchOption.TopDirectoryOnly)
                    .Concat(Directory.EnumerateFiles(rawDir, "*.yrm", SearchOption.TopDirectoryOnly))
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                continue;
            }

            bool isDefaultSource = rawDir.IndexOf("DefaultMaps", StringComparison.OrdinalIgnoreCase) >= 0;

            foreach (var mapFile in mapFiles)
            {
                var id = Path.GetFileNameWithoutExtension(mapFile);
                if (seenIds.Contains(id)) continue;

                var info = TryParseMapFile(mapFile, isDefaultSource);
                if (info == null) continue;

                seenIds.Add(id);
                results.Add(info);
            }
        }

        return OrderForDisplay(results);
    }

    private static IReadOnlyList<GameMapInfo> OrderForDisplay(IEnumerable<GameMapInfo> maps) =>
        maps
            .OrderBy(m => m.Id.Equals("围困之都", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public GameMapInfo? TryParseMapFile(string mapFilePath, bool isBundledDefault = false) =>
        TryParseMapFile(mapFilePath, isBundledDefault, null);

    private static GameMapInfo? TryParseMapFile(string mapFilePath, bool isBundledDefault, IniSection? skirmish)
    {
        try
        {
            var ini = IniDocument.LoadFile(mapFilePath, MapSections);
            var id = Path.GetFileNameWithoutExtension(mapFilePath);
            var rawName = ini.GetValue("Basic", "Name", id);
            var displayName = CleanDisplayName(rawName, id);

            int numStarts = ini.GetInt("Header", "NumberStartingPoints", 0);
            int maxPlayers = ini.GetInt("Basic", "MaxPlayer", numStarts > 0 ? numStarts : 4);
            int minPlayers = ini.GetInt("Basic", "MinPlayer", Math.Min(2, maxPlayers));
            if (maxPlayers <= 0) maxPlayers = Math.Max(2, numStarts);
            if (maxPlayers > 8) maxPlayers = 8;
            if (minPlayers <= 0 || minPlayers > maxPlayers) minPlayers = Math.Min(2, maxPlayers);

            bool official = isBundledDefault || ini.GetBool("Basic", "Official", true);
            string rawModes = ini.GetValue("Basic", "GameMode", string.Empty);
            var modes = skirmish == null ? ParseModes(rawModes) : new[] { TraditionalMode };

            int startX = ini.GetInt("Header", "StartX", 0);
            int startY = ini.GetInt("Header", "StartY", 0);
            int width = Math.Max(1, ini.GetInt("Header", "Width", 100));
            int height = Math.Max(1, ini.GetInt("Header", "Height", 100));

            var markers = ParseWaypoints(ini, numStarts > 0 ? numStarts : maxPlayers, startX, startY, width, height);
            if (skirmish != null)
            {
                if (int.TryParse(skirmish.Get("MaxPlayers"), out int limit))
                    maxPlayers = Math.Min(maxPlayers, limit);
                // Slot numbers are passed to the engine. A missing start leaves a gap.
                markers = markers.Take(maxPlayers).TakeWhile((point, i) => point.Index == i + 1).ToArray();
                maxPlayers = markers.Count;
                if (maxPlayers < Math.Max(2, minPlayers)) return null;
            }

            var pngPath = Path.ChangeExtension(mapFilePath, ".png");
            string cover = File.Exists(pngPath) ? pngPath : string.Empty;

            var tags = new List<string>();
            tags.Add(official ? "官方" : "社区");
            tags.Add(maxPlayers <= 4 ? "紧凑" : "大型");
            if (displayName.Contains("冰") || displayName.Contains("北极") || displayName.Contains("白令"))
                tags.Add("极地");
            else if (displayName.Contains("埃及") || displayName.Contains("黄金"))
                tags.Add("高矿");
            else
                tags.Add("平衡");

            var desc = KnownDescriptions.TryGetValue(id, out var known)
                ? known
                : $"标准 YR 对战战区（{minPlayers}-{maxPlayers} 人）。地图尺寸 {width}x{height}，支持 {markers.Count} 个初始部署点。";

            return new GameMapInfo
            {
                Id = id,
                DisplayName = displayName,
                FilePath = mapFilePath,
                CoverImagePath = cover,
                MinPlayers = minPlayers,
                MaxPlayers = maxPlayers,
                IsOfficial = official,
                SourceTag = official ? "官方战区" : "非官方/自定义",
                Modes = modes,
                Tags = tags,
                Description = desc,
                SpawnPoints = markers
            };
        }
        catch
        {
            return null;
        }
    }

    private static string CleanDisplayName(string rawName, string fallbackId)
    {
        if (string.IsNullOrWhiteSpace(rawName)) return fallbackId;
        var trimmed = rawName.Trim();
        int closeParen = trimmed.IndexOf(')');
        if (trimmed.StartsWith("(") && closeParen > 0 && closeParen < trimmed.Length - 1)
        {
            var after = trimmed.Substring(closeParen + 1).Trim();
            // If file name is Chinese and map internal name is ASCII, prefer Chinese file name for display
            bool rawHasCjk = after.Any(c => c >= 0x4E00 && c <= 0x9FFF);
            bool idHasCjk = fallbackId.Any(c => c >= 0x4E00 && c <= 0x9FFF);
            if (!rawHasCjk && idHasCjk)
                return fallbackId;
            return after;
        }
        return fallbackId.Any(c => c >= 0x4E00 && c <= 0x9FFF) && !trimmed.Any(c => c >= 0x4E00 && c <= 0x9FFF)
            ? fallbackId
            : trimmed;
    }

    private static IReadOnlyList<string> ParseModes(string rawModes)
    {
        var list = new List<string> { "标准对战[传统]" };
        if (rawModes.IndexOf("high", StringComparison.OrdinalIgnoreCase) >= 0)
            list.Add("极速经济[高矿]");
        return list;
    }

    private static IReadOnlyList<MapWaypointMarker> ParseWaypoints(
        IniDocument ini,
        int count,
        int startX,
        int startY,
        int width,
        int height)
    {
        var raw = new List<(int Index, int X, int Y)>();
        int limit = Math.Clamp(count, 0, 8);
        for (int i = 1; i <= limit; i++)
        {
            var val = ini.GetValue("Header", $"Waypoint{i}");
            if (string.IsNullOrWhiteSpace(val)) continue;
            var parts = val.Split(',');
            if (parts.Length != 2) continue;
            if (!int.TryParse(parts[0].Trim(), out int wx) || !int.TryParse(parts[1].Trim(), out int wy)) continue;
            if (wx == 0 && wy == 0) continue;
            raw.Add((i, wx, wy));
        }

        if (raw.Count == 0) return Array.Empty<MapWaypointMarker>();

        // Normalize waypoint coordinates smoothly onto preview image space [0.12..0.88]
        int minX = raw.Min(p => p.X);
        int maxX = raw.Max(p => p.X);
        int minY = raw.Min(p => p.Y);
        int maxY = raw.Max(p => p.Y);

        double spanX = Math.Max(1.0, Math.Max(width, maxX - minX + 12));
        double spanY = Math.Max(1.0, Math.Max(height, maxY - minY + 12));

        var list = new List<MapWaypointMarker>(raw.Count);
        foreach (var (idx, wx, wy) in raw)
        {
            double nx = raw.Count > 1
                ? 0.14 + 0.72 * ((wx - minX) / Math.Max(1.0, maxX - minX))
                : Math.Clamp((wx - startX) / spanX, 0.15, 0.85);
            double ny = raw.Count > 1
                ? 0.14 + 0.72 * ((wy - minY) / Math.Max(1.0, maxY - minY))
                : Math.Clamp((wy - startY) / spanY, 0.15, 0.85);

            // Guard against degenerate single-axis distributions
            if (double.IsNaN(nx)) nx = 0.5;
            if (double.IsNaN(ny)) ny = 0.5;

            list.Add(new MapWaypointMarker
            {
                Index = idx,
                CellX = wx,
                CellY = wy,
                NormX = Math.Clamp(nx, 0.10, 0.90),
                NormY = Math.Clamp(ny, 0.10, 0.90)
            });
        }

        return list;
    }
}
