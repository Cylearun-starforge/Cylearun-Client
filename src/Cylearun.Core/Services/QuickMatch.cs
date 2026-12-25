using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;

namespace Cylearun.Core.Services;

public sealed record QuickMatch(string? GameMode = null, string? MapName = null, int? MaxPlayers = null)
{
    public MultiplayerRoomInfo? FindRoom(IEnumerable<MultiplayerRoomInfo> visibleRooms, IReadOnlyList<GameMapInfo> maps)
    {
        // Use the same expiry as the CnCNet directory, including between maintenance ticks.
        var cutoff = DateTime.UtcNow.AddSeconds(-90);
        // Matching on custom map bytes is reserved for explicit joins.
        var officialMaps = maps.Where(map => map.IsOfficial).ToArray();
        return visibleRooms.Where(room =>
                room.LastUpdatedUtc >= cutoff && IsKnownListing(room) &&
                !room.IsOfficialYrChannel && !room.IsLoadedGame && !room.IsLadder &&
                !room.IsLocked && !room.HasPassword && room.CurrentPlayers < room.MaxPlayers &&
                (GameMode == null || GameModeCatalog.CatalogId(GameMode) == GameModeCatalog.CatalogId(room.GameMode)) &&
                (MapName == null || MapName == room.MapName) &&
                (MaxPlayers == null || MaxPlayers == room.MaxPlayers))
            .OrderBy(room => room.PingMs > 0 ? room.PingMs : int.MaxValue)
            .FirstOrDefault(room =>
            {
                try
                {
                    using var file = RoomMapFile.OpenForRoom(officialMaps, room);
                    return room.GameVersion == CnCNetProtocol.RoomVersion(file.Map.IsLightCone, fullOptions: true) &&
                        room.CurrentPlayers < file.Map.MaxPlayers && room.MaxPlayers >= file.Map.MinPlayers;
                }
                catch (InvalidOperationException) { return false; }
            });
    }

    private static bool IsKnownListing(MultiplayerRoomInfo room)
    {
        const string prefix = "#cy-game";
        return GameModeCatalog.IsValidId(room.GameMode) &&
            room.RoomId == room.ChannelName && room.ChannelName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            room.ChannelName.Length > prefix.Length && room.ChannelName.Skip(prefix.Length).All(c => c is >= '0' and <= '9') &&
            !string.IsNullOrWhiteSpace(room.RoomName) && !string.IsNullOrWhiteSpace(room.HostName) &&
            room.CurrentPlayers == room.PlayerNames.Count && room.PlayerNames.Contains(room.HostName, StringComparer.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(room.TunnelAddress) && !string.IsNullOrWhiteSpace(room.TunnelName);
    }
}
