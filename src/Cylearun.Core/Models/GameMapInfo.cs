using Cylearun.Core.Services;

namespace Cylearun.Core.Models;

public sealed class MapWaypointMarker
{
    public int Index { get; init; } // 1..8
    public int CellX { get; init; }
    public int CellY { get; init; }
    public double NormX { get; init; } // 0..1 on preview image
    public double NormY { get; init; } // 0..1 on preview image
}

public sealed record MapPreview(int Width, int Height, byte[] Rgb);

public sealed class GameMapInfo
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    internal string CatalogDescription { get; init; } = "";
    internal string CatalogKey { get; init; } = "";
    public string FilePath { get; init; } = string.Empty;
    internal bool IsIndexedBattleMap { get; init; }
    internal bool IsPreviewOnly { get; init; }
    internal bool IsLightCone { get; init; }
    internal GameOptionsCatalog? GameOptions { get; init; }
    internal long SourceLength { get; init; }
    internal byte[] SourceSha256 { get; init; } = Array.Empty<byte>();
    internal byte[]? AuthoredTitleSha256 { get; init; }
    public string CoverImagePath { get; init; } = string.Empty;
    // Only CY's original promotional artwork includes the map name.
    public bool NeedsCoverTitle => IsLightCone || !IsOfficial;
    public MapPreview? Preview { get; init; }
    private MapIntelligence? _intelligence;
    private readonly string _author = "";
    private readonly string _description = "";
    private readonly IReadOnlyList<MapLandmark> _landmarks = Array.Empty<MapLandmark>();
    public IReadOnlyList<MapLandmark> Landmarks { get => _intelligence?.Landmarks ?? _landmarks; init => _landmarks = value; }
    public string Author { get => string.IsNullOrWhiteSpace(_intelligence?.Author) ? _author : _intelligence.Author; init => _author = value; }
    public string Description { get => string.IsNullOrWhiteSpace(_intelligence?.Briefing) ? _description : _intelligence.Briefing; init => _description = value; }

    internal GameMapInfo WithIntelligence(MapIntelligence intelligence)
    {
        // The original spawn data, byte identity and decoded terrain stay attached to this selection.
        var updated = (GameMapInfo)MemberwiseClone();
        updated._intelligence = intelligence;
        return updated;
    }
    public string Theater { get; init; } = string.Empty;
    public string SizeLabel { get; init; } = string.Empty;
    public string PlayableSizeLabel { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, int> Facilities { get; init; } = new Dictionary<string, int>();
    public int MinPlayers { get; init; } = 2;
    public int MaxPlayers { get; init; } = 4;
    public bool IsOfficial { get; init; } = true;
    public string SourceTag { get; init; } = "官方战区";
    public string CustomSkirmishWarning { get; init; } = string.Empty;
    public string ExtraIniName { get; init; } = string.Empty;
    public IReadOnlyList<string> CatalogModes { get; init; } = new[] { "标准对决-传统" };
    public IReadOnlyList<string> Modes { get; init; } = new[] { "标准对战[传统]" };
    public bool DisableNavalCombat { get; init; }
    public IReadOnlyList<GameModeDefinition> ModeDefinitions { get; init; } = Array.Empty<GameModeDefinition>();
    public GameModeDefinition? GetMode(string mode)
    {
        var id = GameModeCatalog.CatalogId(mode);
        return ModeDefinitions.FirstOrDefault(entry => string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase));
    }
    public GameMatchOptions ApplyForcedOptions(GameMatchOptions options, bool network)
    {
        var effective = options.Copy();
        GetMode(options.GameMode)?.Apply(effective, network, IsLightCone);
        if (DisableNavalCombat) effective.NavalCombat = false;
        return effective;
    }
    public bool SupportsMode(string mode) => GameModeCatalog.IsValidId(mode) &&
        Modes.Any(candidate => GameModeCatalog.CatalogId(candidate) == GameModeCatalog.CatalogId(mode));
    public IReadOnlyList<string> Tags { get; init; } = new[] { "均衡", "经典" };
    public IReadOnlyList<MapWaypointMarker> SpawnPoints { get; init; } = Array.Empty<MapWaypointMarker>();

    private string PlayerRange => MinPlayers == MaxPlayers ? $"{MaxPlayers}" : $"{MinPlayers}-{MaxPlayers}";
    public string PlayerRangeLabel => $"{PlayerRange} Player";
    public string PlayerCountBadge => $"({PlayerRange})";
    public string PlayerCountText => FormatPlayerCount(MinPlayers, MaxPlayers);
    internal static string FormatPlayerCount(int min, int max) =>
        min == max ? $"{max} 人" : $"{min} 至 {max} 人";
}
