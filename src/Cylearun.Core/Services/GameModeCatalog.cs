using Cylearun.Core.Ini;
using Cylearun.Core.Models;

namespace Cylearun.Core.Services;

/// <summary>Resolved local rules for one map and mode. Only the mode ID travels in room state.</summary>
public sealed class GameModeDefinition
{
    public string Id { get; init; } = "";
    public bool ForceNoTeams { get; init; }
    public string UIName { get; init; } = "";
    // Mode INI source, resolved by MatchRuleFiles only under the game root.
    public string CustomIniPath { get; init; } = "";
    public string MapCodeIniName { get; init; } = "";
    public IReadOnlyDictionary<string, string> ForcedOptions { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> ForcedSpawnIniOptions { get; init; } = new Dictionary<string, string>();
    internal IniDocument? Controls { get; init; }
    internal int CatalogOrder { get; init; } = int.MaxValue;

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
        IniSection? map = null, int order = int.MaxValue)
    {
        Dictionary<string, string> Resolve(string key, bool spawn)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Merge(IniSection? section)
            {
                if (section == null) return;
                foreach (var entry in section.Entries) result[entry.Key] = entry.Value;
            }
            if (spawn) Merge(controls.GetSection(key));
            Merge(catalog.GetSection(catalog.GetValue(id, key, spawn ? id + key : "")));
            if (map != null)
                foreach (var section in map.Get(key).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    Merge(catalog.GetSection(section));
            return result;
        }

        return new GameModeDefinition
        {
            Id = id,
            CatalogOrder = order,
            ForceNoTeams = catalog.GetBool(map?.Name ?? "", "ForceNoTeams", catalog.GetBool(id, "ForceNoTeams")),
            UIName = catalog.GetValue(id, "UIName"),
            CustomIniPath = catalog.GetValue(id, "CustomIniPath"),
            // IniDocument also accepts the older MapCodeININame spelling (case insensitive).
            MapCodeIniName = catalog.GetValue(id, "MapCodeIniName"),
            Controls = controls,
            ForcedOptions = Resolve("ForcedOptions", false),
            ForcedSpawnIniOptions = Resolve("ForcedSpawnIniOptions", true)
        };
    }
}
