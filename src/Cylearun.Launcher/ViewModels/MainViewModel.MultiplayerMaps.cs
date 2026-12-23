using Cylearun.Core.Models;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private IEnumerable<GameMapInfo> RoomMaps => _previewMapsOnly ? Array.Empty<GameMapInfo>() : AllMaps;
    private string? _roomMapError;

    private GameMapInfo? ResolveRoomMap(MultiplayerRoomInfo room)
    {
        try
        {
            using var file = RoomMapFile.OpenForRoom(RoomMaps, room);
            if (LobbyError == _roomMapError) LobbyError = "";
            _roomMapError = null;
            return file.Map;
        }
        catch (InvalidOperationException ex)
        {
            LobbyError = _roomMapError = ex.Message;
            return null;
        }
    }

    private Task BroadcastRoomOptionsAsync(IReadOnlyList<PlayerSlot> slots, bool mapChanged)
    {
        // A seat or mode edit must never silently adopt changed bytes from disk.
        if (!mapChanged)
        {
            var room = _cncnet.ActiveRoom?.Room ?? throw new InvalidOperationException("已离开联机房间。");
            return _cncnet.BroadcastRoomStateAsync(slots, room.MapName, OptGameMode);
        }
        using var file = RoomMapFile.OpenSelected(RoomMaps, SelectedMap);
        return _cncnet.BroadcastRoomStateAsync(slots, file.Map.DisplayName, OptGameMode, file.Sha1);
    }

    private async Task StartHostedMatchAsync()
    {
        var room = _cncnet.ActiveRoom?.Room ?? throw new InvalidOperationException("已离开联机房间。");
        using var file = RoomMapFile.OpenForRoom(RoomMaps, room);
        if (file.Map != SelectedMap)
            throw new InvalidOperationException("所选地图与房间地图不同，请重新选择。");
        await _cncnet.LaunchHostedMatchAsync(OccupiedSlots(), MatchOptions, file.Map, ct: _lifetime.Token);
    }

    private async Task ToggleRoomReadyAsync()
    {
        var session = _cncnet.ActiveRoom ?? throw new InvalidOperationException("已离开联机房间。");
        if (!session.IsReady)
        {
            using var file = RoomMapFile.OpenForRoom(RoomMaps, session.Room);
        }
        await _cncnet.ToggleReadyAsync();
    }
}
