using System.Diagnostics;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    private IEnumerable<GameMapInfo> RoomMaps => _previewMapsOnly ? Array.Empty<GameMapInfo>() : AllMaps;
    private string? _roomMapError;
    // Only the UI thread changes this. Network callbacks capture the click before queuing UI work.
    private volatile RoomLaunchReadiness? _guestReady;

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
        if (!CanPlayCurrentVersion()) return;
        if (_cncnet.ActiveRoom is not { IsHost: true } current || current.Room.ChannelName != MultiplayerRoomChannel)
            throw new InvalidOperationException("已离开联机房间。");
        if (IsLocalGameRunning()) throw new InvalidOperationException("游戏正在运行，请先退出当前对局。");
        var room = current.Room;
        using var file = RoomMapFile.OpenForRoom(RoomMaps, room);
        if (file.Map != SelectedMap)
            throw new InvalidOperationException("所选地图与房间地图不同，请重新选择。");
        _launcherService.ValidateMatch(Settings, file.Map);
        RoomLaunchReadiness.CheckCapacity(room, file.Map, current.Slots);
        var slots = OccupiedSlots();
        RoomLaunchReadiness.CheckCapacity(room, file.Map, slots);
        RoomLaunchReadiness.RequireGuests(_cncnet.CurrentNick, current.Slots);
        RoomLaunchReadiness.RequireGuests(_cncnet.CurrentNick, slots);
        await _cncnet.LaunchHostedMatchAsync(slots, MatchOptions, file.Map, ct: _lifetime.Token);
    }

    private async Task ToggleRoomReadyAsync()
    {
        if (_cncnet.ActiveRoom is not { IsHost: false } session || session.Room.ChannelName != MultiplayerRoomChannel)
            throw new InvalidOperationException("已离开联机房间。");
        RoomLaunchReadiness? ready = null;
        if (!IsRoomReady)
        {
            if (!CanPlayCurrentVersion()) return;
            if (IsLocalGameRunning()) throw new InvalidOperationException("游戏正在运行，请先退出当前对局。");
            using var file = RoomMapFile.OpenForRoom(RoomMaps, session.Room);
            ready = new RoomLaunchReadiness(session.Room);
            if (!ready.Matches(ActiveRoomSession) || file.Map != SelectedMap)
                throw new InvalidOperationException("房间地图已变更，请确认后重新准备。");
            _launcherService.ValidateMatch(Settings, file.Map);
        }
        _guestReady = ready;
        try
        {
            await _cncnet.SetGuestReadyAsync(ready);
        }
        catch
        {
            if (ReferenceEquals(ready, _guestReady)) _guestReady = null;
            SyncRoom(_cncnet.ActiveRoom);
            throw;
        }
    }

    private void OnRoomStateChanged(CnCNetRoomSession? snapshot)
    {
        var ready = _guestReady;
        OnUi(() =>
        {
            // Even when the latest state is A again, a queued A → B → A or leave → rejoin cancels the old click.
            if (ReferenceEquals(ready, _guestReady))
            {
                _guestReady = snapshot?.IsReady == true ? ready?.AfterRoomChange(snapshot) : null;
                if (ready != null && _guestReady == null && snapshot is { IsHost: false })
                    LobbyError = "房间状态已更新，请确认地图后重新准备。";
            }
            SyncRoom(_cncnet.ActiveRoom);
        });
    }

    private void OnMatchLaunchReady(IniDocument ini, NetworkMatchSessionConfig config, MultiplayerRoomInfo room)
    {
        var whenReceived = config.GuestReady;
        OnUi(() =>
        {
            if (_cncnet.ActiveRoom is not { } current || current.Room.ChannelName != room.ChannelName ||
                current.Room.HostName != room.HostName) return;
            var ready = _guestReady;
            // Consume this click even if the launch fails. A later click must survive an older queued launch.
            var consume = ready != null && ReferenceEquals(whenReceived, ready);
            if (consume) _guestReady = null;
            V3LocalTunnelBridge? bridge = null;
            try
            {
                bridge = _cncnet.TakeMatchBridge(config);
                RoomLaunchReadiness.RequireLaunch(current, config, whenReceived, ready, IsLocalGameRunning());
                using var file = RoomMapFile.OpenForLaunch(RoomMaps, current.Room, room, ini.GetValue("Settings", "MapName"));
                RoomLaunchReadiness.CheckCapacity(current.Room, file.Map, ini);
                if (!CanPlayCurrentVersion()) return;
                // Start synchronously while the map is locked. Only process observation is asynchronous.
                _ = PlayMatchAsync(() => _launcherService.LaunchSkirmish(ini, Settings, file.Map),
                    room.MapName, room.GameMode, LocalFaction(RoomSlots), network: true,
                    bridge: bridge);
                bridge = null;
            }
            catch (Exception ex) { LobbyError = ex.Message; }
            finally
            {
                bridge?.Dispose();
                if (consume && !_lifetime.IsCancellationRequested) SyncRoom(_cncnet.ActiveRoom);
            }
        });
    }

    private bool IsLocalGameRunning()
    {
        if (_skirmishRunning) return true;
        foreach (var name in new[] { "gamemd", "gamemd-spawn", "Syringe" })
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            if (processes.Length > 0) return true;
        }
        return false;
    }
}
