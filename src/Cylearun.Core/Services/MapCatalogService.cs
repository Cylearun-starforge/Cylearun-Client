using System.Security.Cryptography;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public sealed class MapCatalogService
{
    private sealed record BattleMap(string CatalogKey, IniSection Section, string[] DeclaredModes, GameModeDefinition[] Definitions, bool DisableNavalCombat, bool IsCoop);
#if DEBUG || DEVELOPER
    private const bool IncludeTestMode = true;
#else
    private const bool IncludeTestMode = false;
#endif
    private static readonly string[] MapSections = { "Header", "Basic", "Map", "Waypoints", "Structures", "Preview", "PreviewPack", "ForcedOptions", "ForcedSpawnIniOptions", LightConeIntelligence.Section };

    private static readonly Dictionary<string, string> KnownDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["围困之都"] = "多座桥梁连接城市街区。占领中央商业区的油井，利用沿街建筑掩护部队。",
        ["冰天雪地"] = "外围富矿与宽阔冰原为多线装甲推进提供了广阔舞台。",
        ["埃及之旅"] = "以金字塔与尼罗河谷为背景的对称战区，适合高节奏的步兵与载具协同扩张。",
        ["白令海峡"] = "高寒海峡地形将地图分隔为多个岛屿与半岛，海陆空协同打击至关重要。",
        ["北极圈"] = "经典环形岛屿地图，狭窄通道极易形成重装对峙，空军与超武往往成为破局点。",
        ["标准锦标赛-A"] = "面向天梯与赛事优化的竞技地图，开矿节奏紧凑、地形公平对称。",
        ["重返巴黎"] = "围绕城市广场与铁塔展开的巷战地图，适合擅长步兵驻防与精准突击的指挥官。",
        ["猪猡湾"] = "热带海湾与浅滩地形，提供多条侧翼绕后路线，考验多线侦察与防骚扰能力。",
        ["黄金国"] = "富饶的矿脉资源使该地图节奏极快，适合体验大规模重型科技集群决战。",
        ["美国小镇"] = "开阔公路与密集民居构成的典型遭遇战地图，前期抢占中心枢纽极为关键。"
    };

    private static IniDocument LoadControls(string gameDirectory)
    {
        var doc = new IniDocument();
        var lobbyBase = Path.Combine(gameDirectory, "Resources", "GameLobbyBase.ini");
        if (File.Exists(lobbyBase))
        {
            foreach (var sec in IniDocument.LoadFile(lobbyBase).Sections)
                foreach (var kv in sec.Entries)
                    doc.SetValue(sec.Name, kv.Key, kv.Value);
        }
        var file = Path.Combine(gameDirectory, "Resources", "GameOptions.ini");
        if (File.Exists(file))
        {
            foreach (var sec in IniDocument.LoadFile(file).Sections)
                foreach (var kv in sec.Entries)
                    doc.SetValue(sec.Name, kv.Key, kv.Value);
        }
        return doc;
    }

    public IReadOnlyList<GameMapInfo> LoadSkirmishMaps(string gameDirectory)
    {
        if (!Directory.Exists(gameDirectory)) return Array.Empty<GameMapInfo>();

        bool lightCone = SettingsService.IsLightCone(gameDirectory);
        IniDocument catalog, controls;
        List<(string Key, string FilePath)> files;
        try
        {
            string index = lightCone ? "LightConeMaps.ini" : "CylearunMaps.ini";
            catalog = IniDocument.LoadFile(Path.Combine(gameDirectory, "INI", index));
            controls = LoadControls(gameDirectory);
            files = EnumerateOfficialMapFiles(gameDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Array.Empty<GameMapInfo>();
        }

        if (catalog.GetSection("MultiMaps") is not { } multiMaps) return Array.Empty<GameMapInfo>();
        var gameOptions = FactionCatalog.Load(gameDirectory, lightCone);
        var indexed = multiMaps.Entries.Select(entry => NormalizeIndexedKey(entry.Value))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var order = GameModeCatalog.Order(catalog, multiMaps);

        var maps = new List<GameMapInfo>();
        // Resolve catalog keys from real files. Never use an INI value as a path.
        foreach (var (key, file) in files)
        {
            var section = catalog.GetSection(key) ?? catalog.GetSection(key.Replace('\\', '/'));
            if (!indexed.Contains(key) || section == null) continue;
            var modes = section.Get("GameModes").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var playable = modes.Where(m => GameModeCatalog.IsValidId(m) && (IncludeTestMode || !m.Equals("测试", StringComparison.OrdinalIgnoreCase)))
                .Distinct()
                .Select(mode => GameModeCatalog.Read(catalog, mode, controls, section, order.GetValueOrDefault(mode, int.MaxValue))).ToArray();
            if (playable.Length == 0) continue;

            bool disableNaval = !catalog.GetBool(section.Get("ForcedOptions"), "chkNavalCombat", defaultValue: true);
            bool isCoop = catalog.GetBool(section.Name, "IsCoopMission") || playable.Any(m => catalog.GetBool(m.Id, "IsCoopMission"));
            var map = TryParseMapFile(file, false, new BattleMap(key, section, modes, playable, disableNaval, isCoop),
                lightCone: lightCone, gameOptions: gameOptions);
            if (map != null) maps.Add(map);
        }
        return OrderForDisplay(maps);
    }

    private static string? NormalizeIndexedKey(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return null;
        var parts = trimmed.Split('\\', '/');
        if (parts.Length < 2 || parts.Any(p => p.Length == 0 || p is "." or ".." || p.EndsWith('.') || p.EndsWith(' ') ||
                p.Contains(':') || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            return null;
        return string.Join('\\', parts);
    }

    private static List<(string Key, string FilePath)> EnumerateOfficialMapFiles(string gameDirectory)
    {
        var result = new List<(string Key, string FilePath)>();
        var mapsRoot = new DirectoryInfo(Path.Combine(gameDirectory, "Maps"));
        if (!mapsRoot.Exists || mapsRoot.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            mapsRoot.Parent?.Attributes.HasFlag(FileAttributes.ReparsePoint) == true)
            return result;

        var skipReparse = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        var stack = new Stack<(DirectoryInfo Dir, string Prefix)>();
        stack.Push((mapsRoot, "Maps"));

        while (stack.Count > 0)
        {
            var (dir, prefix) = stack.Pop();
            foreach (var file in dir.EnumerateFiles("*.map", skipReparse))
                result.Add((prefix + @"\" + Path.GetFileNameWithoutExtension(file.Name), file.FullName));
            foreach (var child in dir.EnumerateDirectories("*", skipReparse))
            {
                if (prefix == "Maps" && (child.Name.Equals("Custom", StringComparison.OrdinalIgnoreCase) ||
                    (!IncludeTestMode && child.Name.Equals("Test", StringComparison.OrdinalIgnoreCase))))
                    continue;
                stack.Push((child, prefix + @"\" + child.Name));
            }
        }
        return result;
    }

    public IReadOnlyList<GameMapInfo> LoadCustomMaps(string gameDirectory, GameMapInfo? preserveSelection = null)
    {
        if (!Directory.Exists(gameDirectory)) return Array.Empty<GameMapInfo>();
        var root = new DirectoryInfo(Path.Combine(gameDirectory, "Maps", "Custom"));
        try
        {
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                root.Parent!.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Array.Empty<GameMapInfo>();
            var files = root.EnumerateFiles("*.map", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint });
            bool lightCone = SettingsService.IsLightCone(gameDirectory);
            var index = Path.Combine(gameDirectory, "INI", lightCone ? "LightConeMaps.ini" : "CylearunMaps.ini");
            var catalog = File.Exists(index) ? IniDocument.LoadFile(index) : new IniDocument();
            var controls = LoadControls(gameDirectory);
            var gameOptions = FactionCatalog.Load(gameDirectory, lightCone);
            var maps = files.Select(file => TryParseMapFile(file.FullName, false, null, custom: true, lightCone: lightCone,
                    customCatalog: catalog, customControls: controls, gameOptions: gameOptions))
                .OfType<GameMapInfo>();
            // A room compares the selected object with the verified file. A rescan alone must not
            // replace it or invalidate readiness, but a new file at the same path needs confirmation.
            if (preserveSelection is { IsOfficial: false, IsPreviewOnly: false } selected && selected.IsLightCone == lightCone)
                maps = maps.Select(map => map.FilePath == selected.FilePath &&
                    map.SourceSha256.AsSpan().SequenceEqual(selected.SourceSha256) ? selected : map);
            return OrderForDisplay(maps);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<GameMapInfo>();
        }
    }

#if DEBUG || DEVELOPER
    public IReadOnlyList<GameMapInfo> LoadUnindexedDiagnosticMaps(
        string gameDirectory,
        string subFolder,
        IReadOnlySet<string> excludedFullPaths)
    {
        if (!Directory.Exists(gameDirectory)) return Array.Empty<GameMapInfo>();
        try
        {
            var gameRoot = new DirectoryInfo(gameDirectory);
            var mapsDir = new DirectoryInfo(Path.Combine(gameDirectory, "Maps"));
            var targetRoot = new DirectoryInfo(Path.Combine(mapsDir.FullName, subFolder));
            if (!targetRoot.Exists ||
                gameRoot.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                mapsDir.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                targetRoot.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return Array.Empty<GameMapInfo>();

            bool lightCone = SettingsService.IsLightCone(gameDirectory);
            var index = Path.Combine(gameDirectory, "INI", lightCone ? "LightConeMaps.ini" : "CylearunMaps.ini");
            var catalog = File.Exists(index) ? IniDocument.LoadFile(index) : new IniDocument();
            var controls = LoadControls(gameDirectory);
            var gameOptions = FactionCatalog.Load(gameDirectory, lightCone);
            var order = GameModeCatalog.Order(catalog, catalog.GetSection("MultiMaps") ?? new IniSection("MultiMaps"));
            string fallbackModeId = subFolder.Equals("Test", StringComparison.OrdinalIgnoreCase) && catalog.ContainsSection("测试")
                ? "测试"
                : GameModeCatalog.TraditionalId;

            var skipReparse = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true };
            var results = new List<GameMapInfo>();
            foreach (var file in targetRoot.EnumerateFiles("*.map", skipReparse))
            {
                if (excludedFullPaths.Contains(file.FullName)) continue;
                string relFromMaps = Path.GetRelativePath(mapsDir.FullName, file.FullName).Replace('/', '\\');
                string key = @"Maps\" + Path.ChangeExtension(relFromMaps, null);
                var section = catalog.GetSection(key) ?? catalog.GetSection(key.Replace('\\', '/'));
                GameMapInfo? parsed = null;
                if (section != null)
                {
                    var modes = section.Get("GameModes").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    var playable = modes.Where(GameModeCatalog.IsValidId)
                        .Distinct()
                        .Select(mode => GameModeCatalog.Read(catalog, mode, controls, section, order.GetValueOrDefault(mode, int.MaxValue)))
                        .ToArray();
                    if (playable.Length > 0)
                    {
                        bool disableNaval = !catalog.GetBool(section.Get("ForcedOptions"), "chkNavalCombat", defaultValue: true);
                        bool isCoop = catalog.GetBool(section.Name, "IsCoopMission") || playable.Any(m => catalog.GetBool(m.Id, "IsCoopMission"));
                        parsed = TryParseMapFile(file.FullName, false, new BattleMap(key, section, modes, playable, disableNaval, isCoop),
                            lightCone: lightCone, gameOptions: gameOptions);
                    }
                }
                parsed ??= TryParseMapFile(file.FullName, false, null, custom: true, lightCone: lightCone,
                    customCatalog: catalog, customControls: controls, gameOptions: gameOptions,
                    diagnosticSoloAllowed: true, diagnosticModeId: fallbackModeId);
                if (parsed != null) results.Add(parsed);
            }
            return OrderForDisplay(results);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<GameMapInfo>();
        }
    }
#endif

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

    private static GameMapInfo? TryParseMapFile(string mapFilePath, bool isBundledDefault, BattleMap? skirmish,
        bool custom = false, bool lightCone = false, IniDocument? customCatalog = null, IniDocument? customControls = null,
        GameOptionsCatalog? gameOptions = null, bool diagnosticSoloAllowed = false, string? diagnosticModeId = null)
    {
        try
        {
            // Keep the file read-locked on Windows while the INI reader and digest see the same map.
            using var source = File.OpenRead(mapFilePath);
            if (source.Length == 0 || (custom && source.Length > 16 * 1024 * 1024)) return null;
            var ini = IniDocument.LoadFile(mapFilePath, MapSections);
            var id = Path.GetFileNameWithoutExtension(mapFilePath);
            var rawName = ini.GetValue("Basic", "Name", id);
            var displayName = CleanDisplayName(rawName, id);
            // Never use the local filename fallback for the shared custom map label.
            var authoredTitle = custom ? ini.GetValue("Basic", "Name").Trim() : "";

            int numStarts = ini.GetInt("Header", "NumberStartingPoints", 0);
            int maxPlayers = ini.GetInt("Basic", "MaxPlayer", numStarts > 0 ? numStarts : 4);
            int declaredMinPlayers = ini.GetInt("Basic", "MinPlayer", Math.Min(2, maxPlayers));
            if (maxPlayers <= 0) maxPlayers = Math.Max(2, numStarts);
            if (maxPlayers > 8) maxPlayers = 8;
            int minPlayers = declaredMinPlayers <= 0 || declaredMinPlayers > maxPlayers
                ? Math.Min(2, maxPlayers) : declaredMinPlayers;

            bool official = !custom && (isBundledDefault || skirmish != null || ini.GetBool("Basic", "Official", true));
            // Legacy multiplayer maps such as 围困之都 omit the standard mode key.
            string rawModes = ini.GetValue("Basic", "GameMode", "standard");
            string customModeId = diagnosticModeId ?? GameModeCatalog.TraditionalId;
            var modes = skirmish?.Definitions.Select(m => m.Id).ToArray() ?? (custom ? new[] { customModeId } : ParseModes(rawModes));

            var customMode = custom
                ? GameModeCatalog.Read(customCatalog ?? new IniDocument(), customModeId,
                    customControls ?? new IniDocument(), ini.GetSection("Basic"), isCustomMap: true, customMapDoc: ini)
                : null;
            bool customCoop = customMode?.IsCoop == true;
            if (customCoop)
            {
                if (string.IsNullOrWhiteSpace(ini.GetValue("Basic", "MinPlayer")))
                {
                    declaredMinPlayers = 1;
                    minPlayers = 1;
                }
                else if (int.TryParse(ini.GetValue("Basic", "MinPlayer"), out int customMin) && customMin >= 1)
                {
                    minPlayers = Math.Min(customMin, maxPlayers);
                }
            }

            bool hasCatalogLimit = int.TryParse(skirmish?.Section.Get("MaxPlayers"), out int limit) && limit > 0;
            if (hasCatalogLimit)
                maxPlayers = Math.Min(maxPlayers, limit);
            bool allowsSolo = diagnosticSoloAllowed || customCoop || (skirmish != null && (skirmish.IsCoop ||
                (hasCatalogLimit && limit == 1) ||
                skirmish.Definitions.Any(m => m.Id.Equals("测试", StringComparison.OrdinalIgnoreCase))));
            if (allowsSolo && skirmish != null && int.TryParse(skirmish.Section.Get("MinPlayers"), out int catalogMin) && catalogMin >= 1)
                minPlayers = Math.Min(catalogMin, maxPlayers);
            var markers = ParseWaypoints(ini, numStarts > 0 ? numStarts : maxPlayers,
                allowMapCells: lightCone && (skirmish != null || diagnosticSoloAllowed),
                allowNonMpCells: skirmish?.IsCoop == true || customCoop);
            // Slot numbers are passed to the engine. A missing start leaves a gap.
            var starts = markers.Take(maxPlayers);
            if (skirmish == null) starts = starts.DistinctBy(point => (point.CellX, point.CellY));
            var usable = starts.TakeWhile((point, i) => point.Index == i + 1).ToArray();
            // Custom-map preflight must honor the author's minimum even when the header contradicts it.
            int requiredStarts = Math.Max(allowsSolo ? 1 : 2, skirmish == null ? declaredMinPlayers : minPlayers);
            string customWarning = skirmish == null
                ? CustomSkirmishWarning(ini, rawModes, usable.Length, requiredStarts, requireStandardTag: !diagnosticSoloAllowed)
                : string.Empty;
            if (skirmish != null || custom)
            {
                if (customWarning.Length > 0 || usable.Length < requiredStarts) return null;
                markers = usable;
                maxPlayers = usable.Length;
                if (minPlayers > maxPlayers) minPlayers = maxPlayers;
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

            MapIntelligence intel;
            try { intel = MapIntelligenceFile.Load(mapFilePath, ini); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                intel = new MapIntelligence();
            }
            var catalogBriefing = skirmish?.Section.Get("Briefing").Trim() ?? "";
            var desc = !custom && KnownDescriptions.TryGetValue(id, out var known)
                ? known
                : catalogBriefing.Length > 0
                    ? catalogBriefing
                    : $"可供 {GameMapInfo.FormatPlayerCount(minPlayers, maxPlayers)}参战，设有 {markers.Count} 个出生点。";
            var mapAuthor = ini.GetValue("Basic", "Author", ini.GetValue("Header", "Author"));
            if (string.IsNullOrWhiteSpace(mapAuthor))
                mapAuthor = skirmish?.Section.Get("Author") ?? "";

            using var sha = SHA256.Create();
            return new GameMapInfo
            {
                Id = id,
                DisplayName = displayName,
                CatalogDescription = skirmish?.Section.Get("Description") ?? "",
                CatalogKey = skirmish?.CatalogKey ?? "",
                FilePath = mapFilePath,
                IsIndexedBattleMap = skirmish != null,
                IsPreviewOnly = skirmish == null && !custom,
                IsLightCone = lightCone,
                GameOptions = gameOptions,
                SourceLength = source.Length,
                SourceSha256 = sha.ComputeHash(source),
                AuthoredTitleSha256 = authoredTitle.Length > 0 ? SHA256.HashData(Encoding.UTF8.GetBytes(authoredTitle)) : null,
                CoverImagePath = cover,
                Preview = MapPreviewReader.Read(ini),
                Author = mapAuthor,
                Theater = ini.GetValue("Map", "Theater").ToUpperInvariant() switch
                {
                    "URBAN" => "城市", "NEWURBAN" => "新城市", "SNOW" => "雪地",
                    "TEMPERATE" => "温带", "DESERT" => "沙漠", "LUNAR" => "月球",
                    _ => "未标注"
                },
                SizeLabel = FormatSize(ini.GetValue("Map", "Size")),
                PlayableSizeLabel = FormatSize(ini.GetValue("Map", "LocalSize")),
                Facilities = CountFacilities(ini.GetSection("Structures")),
                MinPlayers = minPlayers,
                MaxPlayers = maxPlayers,
                IsOfficial = official,
                CustomSkirmishWarning = customWarning,
                SourceTag = official ? "官方战区" : "非官方/自定义",
                Modes = modes,
                ModeDefinitions = skirmish?.Definitions ?? (customMode == null ? Array.Empty<GameModeDefinition>() : new[] { customMode }),
                DisableNavalCombat = skirmish?.DisableNavalCombat == true,
                ExtraIniName = skirmish != null ? skirmish.Section.Get("ExtraIniName") : (custom ? ini.GetValue("Basic", "ExtraIniName") : string.Empty),
                CatalogModes = skirmish?.DeclaredModes ?? new[] { customModeId },
                Tags = tags,
                Description = desc,
                SpawnPoints = markers
            }.WithIntelligence(intel);
        }
        catch
        {
            return null;
        }
    }

    private static string CustomSkirmishWarning(IniDocument ini, string modes, int usable, int required, bool requireStandardTag = true)
    {
        if (!ini.GetBool("Basic", "MultiplayerOnly"))
            return "地图未设为多人对战地图。";
        if (requireStandardTag && !modes.Split(',', StringSplitOptions.TrimEntries).Contains("standard", StringComparer.OrdinalIgnoreCase))
            return "地图未启用标准对战模式。";
        if (usable < required)
            return $"需要至少 {required} 个不同的出生点，从 1 号开始连续编号。";
        return string.Empty;
    }

    private static string FormatSize(string value)
    {
        var parts = value.Split(',');
        return parts.Length == 4 && int.TryParse(parts[2], out int w) && w > 0 &&
            int.TryParse(parts[3], out int h) && h > 0 ? $"{w} × {h}" : "未标注";
    }

    private static IReadOnlyDictionary<string, int> CountFacilities(IniSection? structures)
    {
        var counts = new Dictionary<string, int>();
        if (structures == null) return counts;
        foreach (var entry in structures.Entries)
        {
            var fields = entry.Value.Split(',', 3, StringSplitOptions.TrimEntries);
            if (fields.Length < 3 || !fields[0].Equals("Neutral", StringComparison.OrdinalIgnoreCase)) continue;
            var label = fields[1].ToUpperInvariant() switch
            {
                "CAOILD" => "科技钻油井", "CAHOSP" or "CATHOSP" => "科技医院",
                "CAAIRP" => "科技机场", "CAOUTP" => "科技前哨站",
                "CAMACH" => "科技机器商店", "CASLAB" => "秘密实验室",
                _ => null
            };
            if (label != null) counts[label] = counts.GetValueOrDefault(label) + 1;
        }
        return counts;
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

    private static IReadOnlyList<MapWaypointMarker> ParseWaypoints(IniDocument ini, int count, bool allowMapCells, bool allowNonMpCells = false)
    {
        int startX = ini.GetInt("Header", "StartX");
        int startY = ini.GetInt("Header", "StartY");
        int width = Math.Max(1, ini.GetInt("Header", "Width", 100));
        int height = Math.Max(1, ini.GetInt("Header", "Height", 100));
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

        // Some FA2 exports (剑拔弩张) omit the projected header. Only indexed LC maps
        // may fall back to consecutive in-map starts, never the catalog's preview values.
        if (raw.Count == 0 && allowMapCells && (allowNonMpCells || ini.GetBool("Basic", "MultiplayerOnly")))
        {
            var size = ini.GetValue("Map", "Size").Split(',');
            var crop = ini.GetValue("Map", "LocalSize").Split(',');
            if (size.Length != 4 || crop.Length != 4 ||
                !int.TryParse(size[2], out int mapWidth) || mapWidth is < 1 or > 512 ||
                !int.TryParse(crop[0], out int left) || left is < 0 or > 512 ||
                !int.TryParse(crop[1], out int top) || top is < 0 or > 512 ||
                !int.TryParse(crop[2], out width) || width is < 2 or > 512 ||
                !int.TryParse(crop[3], out height) || height is < 1 or > 512)
                return Array.Empty<MapWaypointMarker>();
            startX = 256 - mapWidth / 2 + left;
            startY = mapWidth / 2 + top + 1;
            width--;
            limit = Math.Min(limit, ini.GetInt("Basic", "MaxPlayer", limit));
            for (int i = 0; i < limit; i++)
            {
                int cell = ini.GetInt("Waypoints", i.ToString());
                int x = cell % 1000, y = cell / 1000;
                if (x is < 1 or > 512 || y is < 1 or > 512) break;
                int wx = 256 + (int)Math.Floor((x - y) / 2.0);
                int wy = (x + y + 1) / 2;
                if (wx < startX || wx > startX + width || wy < startY || wy > startY + height ||
                    raw.Any(p => p.X == wx && p.Y == wy)) break;
                raw.Add((i + 1, wx, wy));
            }
        }
        if (raw.Count == 0) return Array.Empty<MapWaypointMarker>();

        // Header waypoints use the projected preview grid, not isometric cell numbers.
        var list = new List<MapWaypointMarker>(raw.Count);
        foreach (var (idx, wx, wy) in raw)
        {
            list.Add(new MapWaypointMarker
            {
                Index = idx,
                CellX = wx,
                CellY = wy,
                NormX = Math.Clamp((wx - (double)startX) / width, 0, 1),
                NormY = Math.Clamp((wy - (double)startY) / height, 0, 1)
            });
        }

        return list;
    }
}
