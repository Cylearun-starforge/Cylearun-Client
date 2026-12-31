using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

public readonly record struct CoopHouseInfo(int Side, int Color, int StartingLocation);

public enum OptionLockSource
{
    Mode,
    Map,
    Global
}

/// <summary>Resolved local rules for one map and mode. Only the mode ID travels in room state.</summary>
public sealed class GameModeDefinition
{
    public string Id { get; init; } = "";
    public bool ForceNoTeams { get; init; }
    internal OptionLockSource ForceNoTeamsSource { get; init; } = OptionLockSource.Mode;
    public bool IsCoop { get; init; }
    public int CoopDifficultyLevel { get; init; }
    public bool HumanPlayersOnly { get; init; }
    public bool MultiplayerOnly { get; init; }
    public IReadOnlyList<CoopHouseInfo> EnemyHouses { get; init; } = Array.Empty<CoopHouseInfo>();
    public IReadOnlyList<CoopHouseInfo> AllyHouses { get; init; } = Array.Empty<CoopHouseInfo>();
    public IReadOnlyList<int> DisallowedPlayerSides { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> DisallowedHumanPlayerSides { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> DisallowedComputerPlayerSides { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> DisallowedPlayerColors { get; init; } = Array.Empty<int>();
    internal int ForcedCredits { get; init; } = -1;
    internal int ForcedUnitCount { get; init; } = -1;
    internal int NeutralHouseColor { get; init; } = -1;
    internal int SpecialHouseColor { get; init; } = -1;
    internal bool? Bases { get; init; }
    internal bool HasCoopOrSeatRestrictions =>
        IsCoop || CoopDifficultyLevel != 0 || HumanPlayersOnly || MultiplayerOnly ||
        EnemyHouses.Count > 0 || AllyHouses.Count > 0 ||
        DisallowedHumanPlayerSides.Count > 0 || DisallowedComputerPlayerSides.Count > 0 ||
        DisallowedPlayerColors.Count > 0 ||
        ForcedCredits >= 0 || ForcedUnitCount >= 0 || NeutralHouseColor >= 0 || SpecialHouseColor >= 0 || Bases.HasValue;
    public string UIName { get; init; } = "";
    // Mode INI source, resolved by MatchRuleFiles only under the game root.
    public string CustomIniPath { get; init; } = "";
    public string MapCodeIniName { get; init; } = "";
    public IReadOnlyDictionary<string, string> ForcedOptions { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> ForcedSpawnIniOptions { get; init; } = new Dictionary<string, string>();
    internal IReadOnlyDictionary<string, OptionLockSource> ForcedOptionSources { get; init; } =
        new Dictionary<string, OptionLockSource>(StringComparer.OrdinalIgnoreCase);
    internal IReadOnlyDictionary<string, OptionLockSource> ForcedSpawnIniOptionSources { get; init; } =
        new Dictionary<string, OptionLockSource>(StringComparer.OrdinalIgnoreCase);
    internal IniDocument? Controls { get; init; }
    internal int CatalogOrder { get; init; } = int.MaxValue;

    public bool LocksCredits => ForcedOptions.ContainsKey("cmbCredits") || TryGetDirectCreditsLock(out _, out _);
    public bool LocksUnitCount => ForcedOptions.ContainsKey("cmbStartingUnits") || TryGetDirectUnitCountLock(out _, out _);

    public bool TryGetDirectCreditsLock(out int credits, out OptionLockSource source)
    {
        if (ForcedCredits >= 0)
        {
            credits = ForcedCredits;
            source = OptionLockSource.Map;
            return true;
        }
        if (ForcedSpawnIniOptions.TryGetValue("Credits", out var raw) &&
            int.TryParse(raw.Trim(), out int parsed) && parsed >= 0)
        {
            credits = parsed;
            source = ForcedSpawnIniOptionSources.TryGetValue("Credits", out var s) ? s : OptionLockSource.Mode;
            return true;
        }
        credits = -1;
        source = OptionLockSource.Mode;
        return false;
    }

    public bool TryGetDirectUnitCountLock(out int unitCount, out OptionLockSource source)
    {
        if (ForcedUnitCount >= 0)
        {
            unitCount = ForcedUnitCount;
            source = OptionLockSource.Map;
            return true;
        }
        if (ForcedSpawnIniOptions.TryGetValue("UnitCount", out var raw) &&
            int.TryParse(raw.Trim(), out int parsed) && parsed >= 0)
        {
            unitCount = parsed;
            source = ForcedSpawnIniOptionSources.TryGetValue("UnitCount", out var s) ? s : OptionLockSource.Mode;
            return true;
        }
        unitCount = -1;
        source = OptionLockSource.Mode;
        return false;
    }

    internal bool IsLockedCreditsValue(int value)
    {
        if (!LocksCredits) return false;
        var probe = new GameMatchOptions { Credits = -1 };
        Apply(probe, network: true, lightCone: false);
        return probe.Credits >= 0 && probe.Credits == value;
    }

    internal bool IsLockedUnitCountValue(int value)
    {
        if (!LocksUnitCount) return false;
        var probe = new GameMatchOptions { UnitCount = -1 };
        Apply(probe, network: true, lightCone: false);
        return probe.UnitCount >= 0 && probe.UnitCount == value;
    }

    private static readonly int[] LocalSpeeds = { 120, 60, 30, 20, 15, 12, 10 };
    private static readonly int[] LightConeRoomSpeeds = { 60, 45, 30, 20, 15, 12, 10 };

    internal void Apply(GameMatchOptions options, bool network, bool lightCone)
    {
        bool Check(string key, bool fallback) => ForcedOptions.TryGetValue(key, out var raw)
            ? raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw.Equals("yes", StringComparison.OrdinalIgnoreCase) || raw == "1"
            : fallback;
        int Index(string key) => ForcedOptions.TryGetValue(key, out var raw) && int.TryParse(raw, out int index) ? index : -1;
        int Number(string key, int fallback, IReadOnlyList<int> choices)
        {
            int index = Index(key);
            if (index < 0) return fallback;
            var items = Controls?.GetValue(key, "Items");
            if (!string.IsNullOrEmpty(items))
                return int.TryParse(items.Split(',').ElementAtOrDefault(index), out int n) ? n : fallback;
            return index < choices.Count ? choices[index] : fallback;
        }

        options.AllyInGame = Check("chkIngameAllying", options.AllyInGame);
        options.NavalCombat = Check("chkNavalCombat", options.NavalCombat);
        options.Crate = Check("chkCrates", options.Crate);
        options.FastGame = Check("chkShortGame", options.FastGame);
        options.BuildOnAlly = Check("chkBuildOffAlly", options.BuildOnAlly);
        options.McvRedeploy = Check("chkRedeplMCV", options.McvRedeploy);
        options.Superweapons = Check("chkSuperweapons", options.Superweapons);
        options.MultiEngineer = Check("chkMultiEngineer", options.MultiEngineer);
        options.AutoRepair = Check("chkAutoRepair", options.AutoRepair);
        options.BrutalAi = Check("chkBrutalAI", options.BrutalAi);
        options.FreeRadar = Check("chkFreeRadar", options.FreeRadar);
        options.HideLocation = Check("chkNoSpawnPreviews", Check("chkNoSpawnPreview", options.HideLocation));
        options.UnitCount = Number("cmbStartingUnits", options.UnitCount, GameMatchOptions.UnitCountCandidates);
        options.Credits = Number("cmbCredits", options.Credits, GameMatchOptions.CreditCandidates);
        if (TryGetDirectUnitCountLock(out int directUnits, out _))
            options.UnitCount = directUnits;
        if (TryGetDirectCreditsLock(out int directCredits, out _))
            options.Credits = directCredits;
        if (Index("cmbCombatTime") is >= 0 and < 5 and var time)
            options.BattleTime = GameMatchOptions.BattleTimeCandidates[time].Key;
        var speeds = network && lightCone ? LightConeRoomSpeeds : LocalSpeeds;
        int speed = Index(network ? "cmbGameSpeedCap" : "cmbSkirmishGameSpeedCap");
        if (speed >= 0 && speed < speeds.Length) options.Fps = speeds[speed];
    }
}

public static class GameModeCatalog
{
    internal const string TraditionalId = "标准对决-传统";

    // The legacy launcher uses these two spellings in preferences and room advertisements.
    public static string CatalogId(string mode) =>
        mode is GameMatchOptions.TraditionalMode or "标准对战(传统)" ? TraditionalId : mode;

    public static string DisplayName(string mode) =>
        CatalogId(mode) == TraditionalId ? GameMatchOptions.TraditionalMode : mode;

    public static IReadOnlyList<string> Candidates(IEnumerable<GameMapInfo> maps) =>
        maps.SelectMany(map => map.Modes.Select(mode => (Id: CatalogId(mode), Order: map.GetMode(mode)?.CatalogOrder)))
            .OrderBy(item => item.Id == TraditionalId ? -1 : item.Order ?? int.MaxValue)
            .Select(item => DisplayName(item.Id)).Distinct().ToArray();

    // Modes with no section follow the defined ones, in MultiMaps / GameModes order.
    // Neither the localized map names nor the filesystem enumeration affects this order.
    internal static Dictionary<string, int> Order(IniDocument catalog, IniSection index)
    {
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in catalog.Sections) order.Add(section.Name, order.Count);
        foreach (var entry in index.Entries)
            foreach (var mode in catalog.GetValue(entry.Value, "GameModes").Split(',',
                         StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                order.TryAdd(mode, order.Count);
        return order;
    }

    // The wire parser can validate syntax only. Membership is checked against the local map.
    internal static bool IsValidId(string mode) => !string.IsNullOrWhiteSpace(mode) &&
        !mode.Any(char.IsControl) && mode.IndexOfAny(new[] { ';', ',', '/', '\\', ':' }) < 0 && mode is not ("." or "..");

    internal static GameModeDefinition Read(IniDocument catalog, string id, IniDocument controls,
        IniSection? map = null, int order = int.MaxValue, bool isCustomMap = false, IniDocument? customMapDoc = null)
    {
        (Dictionary<string, string> Values, Dictionary<string, OptionLockSource> Sources) Resolve(string key, bool spawn)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var sources = new Dictionary<string, OptionLockSource>(StringComparer.OrdinalIgnoreCase);
            void Merge(IniSection? section, OptionLockSource source)
            {
                if (section == null) return;
                foreach (var entry in section.Entries)
                {
                    result[entry.Key] = entry.Value;
                    sources[entry.Key] = source;
                }
            }
            if (spawn) Merge(controls.GetSection(key), OptionLockSource.Global);
            Merge(catalog.GetSection(catalog.GetValue(id, key, spawn ? id + key : "")), OptionLockSource.Mode);
            if (isCustomMap)
                Merge(customMapDoc?.GetSection(key), OptionLockSource.Map);
            else if (map != null)
                foreach (var section in map.Get(key).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    Merge(catalog.GetSection(section), OptionLockSource.Map);
            return (result, sources);
        }

        static bool? ReadBool(IniSection? sec, string key)
        {
            if (sec == null || !sec.TryGet(key, out var raw)) return null;
            raw = raw.Trim();
            if (raw.Length == 0) return null;
            return raw.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                   raw.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                   raw == "1";
        }

        static int? ReadInt(IniSection? sec, string key) =>
            sec != null && sec.TryGet(key, out var raw) && int.TryParse(raw.Trim(), out int val) ? val : null;

        static int[] ReadInts(IniSection? sec, string key)
        {
            if (sec == null || !sec.TryGet(key, out var raw) || string.IsNullOrWhiteSpace(raw))
                return Array.Empty<int>();
            var list = new List<int>();
            foreach (var part in raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(part, out int v)) list.Add(v);
            return list.ToArray();
        }

        static CoopHouseInfo[] ReadHouses(IniSection? sec, string prefix)
        {
            if (sec == null) return Array.Empty<CoopHouseInfo>();
            var houses = new List<CoopHouseInfo>();
            for (int i = 0; ; i++)
            {
                if (!sec.TryGet(prefix + i, out var raw) || string.IsNullOrWhiteSpace(raw))
                    break;
                var parts = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3 ||
                    !int.TryParse(parts[0], out int side) ||
                    !int.TryParse(parts[1], out int color) ||
                    !int.TryParse(parts[2], out int start))
                    break;
                houses.Add(new CoopHouseInfo(side, color, start));
            }
            return houses.ToArray();
        }

        var modeSec = catalog.GetSection(id);
        bool isCoop = ReadBool(map, "IsCoopMission") ?? ReadBool(modeSec, "IsCoopMission") ?? false;
        int coopDiff = ReadInt(map, "CoopDifficultyLevel") ?? ReadInt(modeSec, "CoopDifficultyLevel") ?? 0;
        bool humanOnly = ReadBool(map, "HumanPlayersOnly") ?? ReadBool(modeSec, "HumanPlayersOnly") ?? false;
        bool mpOnly = ReadBool(map, isCustomMap ? "ClientMultiplayerOnly" : "MultiplayerOnly")
                      ?? ReadBool(modeSec, "MultiplayerOnly") ?? false;
        bool? mapForceNoTeams = ReadBool(map, "ForceNoTeams");
        bool? modeForceNoTeams = ReadBool(modeSec, "ForceNoTeams");
        bool forceNoTeams = !isCoop && (mapForceNoTeams ?? modeForceNoTeams ?? false);
        var forceNoTeamsSource = mapForceNoTeams == true ? OptionLockSource.Map : OptionLockSource.Mode;

        var mapCoopSource = ReadBool(map, "IsCoopMission") == true ? map : null;
        var modeCoopSource = ReadBool(modeSec, "IsCoopMission") == true ? modeSec : null;
        var coopSource = mapCoopSource ?? modeCoopSource;
        var enemyHouses = isCoop ? ReadHouses(coopSource, "EnemyHouse") : Array.Empty<CoopHouseInfo>();
        var allyHouses = isCoop ? ReadHouses(coopSource, "AllyHouse") : Array.Empty<CoopHouseInfo>();

        var disallowedAll = ReadInts(coopSource, "DisallowedPlayerSides")
            .Concat(ReadInts(modeSec, "DisallowedPlayerSides")).Distinct().ToArray();
        var disallowedHuman = disallowedAll
            .Concat(ReadInts(map, "DisallowedHumanPlayerSides"))
            .Concat(ReadInts(modeSec, "DisallowedHumanPlayerSides")).Distinct().ToArray();
        var disallowedComputer = disallowedAll
            .Concat(ReadInts(map, "DisallowedComputerPlayerSides"))
            .Concat(ReadInts(modeSec, "DisallowedComputerPlayerSides")).Distinct().ToArray();
        var disallowedColors = ReadInts(coopSource, "DisallowedPlayerColors").Distinct().ToArray();

        var (forcedOptions, forcedOptionSources) = Resolve("ForcedOptions", false);
        var (forcedSpawnOptions, forcedSpawnSources) = Resolve("ForcedSpawnIniOptions", true);

        return new GameModeDefinition
        {
            Id = id,
            CatalogOrder = order,
            ForceNoTeams = forceNoTeams,
            ForceNoTeamsSource = forceNoTeamsSource,
            IsCoop = isCoop,
            CoopDifficultyLevel = coopDiff,
            HumanPlayersOnly = humanOnly,
            MultiplayerOnly = mpOnly,
            EnemyHouses = enemyHouses,
            AllyHouses = allyHouses,
            DisallowedPlayerSides = disallowedAll,
            DisallowedHumanPlayerSides = disallowedHuman,
            DisallowedComputerPlayerSides = disallowedComputer,
            DisallowedPlayerColors = disallowedColors,
            ForcedCredits = ReadInt(map, "Credits") ?? -1,
            ForcedUnitCount = ReadInt(map, "UnitCount") ?? -1,
            NeutralHouseColor = ReadInt(map, "NeutralColor") ?? -1,
            SpecialHouseColor = ReadInt(map, "SpecialColor") ?? -1,
            Bases = ReadBool(map, "Bases"),
            UIName = catalog.GetValue(id, "UIName"),
            CustomIniPath = catalog.GetValue(id, "CustomIniPath"),
            // IniDocument also accepts the older MapCodeININame spelling (case insensitive).
            MapCodeIniName = catalog.GetValue(id, "MapCodeIniName"),
            Controls = controls,
            ForcedOptions = forcedOptions,
            ForcedOptionSources = forcedOptionSources,
            ForcedSpawnIniOptions = forcedSpawnOptions,
            ForcedSpawnIniOptionSources = forcedSpawnSources
        };
    }
}
