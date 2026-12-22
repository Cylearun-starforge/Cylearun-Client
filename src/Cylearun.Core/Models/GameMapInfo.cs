namespace Cylearun.Core.Models;

public sealed class MapWaypointMarker
{
    public int Index { get; init; } // 1..8
    public int CellX { get; init; }
    public int CellY { get; init; }
    public double NormX { get; init; } // 0..1 on preview image
    public double NormY { get; init; } // 0..1 on preview image
}

public sealed class GameMapInfo
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string CoverImagePath { get; init; } = string.Empty;
    public int MinPlayers { get; init; } = 2;
    public int MaxPlayers { get; init; } = 4;
    public bool IsOfficial { get; init; } = true;
    public string SourceTag { get; init; } = "官方战区";
    public IReadOnlyList<string> Modes { get; init; } = new[] { "标准对战[传统]" };
    public IReadOnlyList<string> Tags { get; init; } = new[] { "均衡", "经典" };
    public string Description { get; init; } = string.Empty;
    public IReadOnlyList<MapWaypointMarker> SpawnPoints { get; init; } = Array.Empty<MapWaypointMarker>();

    public string PlayerRangeLabel => $"{MinPlayers}-{MaxPlayers} Player";
    public string PlayerCountBadge => $"({MinPlayers}-{MaxPlayers})";
}
