using System.Diagnostics;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;

namespace Cylearun.Launcher.ViewModels;

public sealed partial class MainViewModel
{
    public string RoomBlockerPrompt => RoomReadinessProbe.DescribeBlockers(RoomSlots.Select(s => s.Model));
    public int RoomCombatants => RoomSlots.Count(s => s.IsOccupied && s.Model.FactionId != "observer");

    private bool CanConfirmRoom() => !RoomSlots.Any(s => s.IsHuman && (IsRoomHost || s.Model.IsLocalPlayer) &&
        s.Model.ReadyBlocker != RoomReadyBlocker.None);

    private void OnRulesChanged()
    {
        RefreshRules();
        BroadcastOptions();
    }

    private IEnumerable<GameMapInfo> RoomMaps => _previewMapsOnly ? Array.Empty<GameMapInfo>() :
        ActiveRoomSession is { UsesFullOptions: false } ? AllMaps : AllMaps.Concat(InstalledRoomCustomMaps());
    private string? _roomMapError;
    // Only the UI thread changes this. Network callbacks capture the click before queuing UI work.
    private volatile RoomLaunchReadiness? _guestReady;

    private Task UpdateReadinessMapsAsync() => _cncnet.RefreshReadinessMapsAsync(Settings.GameDirectory, RoomMaps);

    private async Task RefreshGuestMapsAsync()
    {
        if (ActiveRoomSession is not { IsHost: false, UsesFullOptions: true } session || _skirmishRunning) return;
        var directory = Settings.GameDirectory;
        var generation = ++_mapRefreshGeneration;
        var catalog = await Task.Run(() => LoadMapCatalog(directory), _lifetime.Token);
        if (_lifetime.IsCancellationRequested || _skirmishRunning || directory != Settings.GameDirectory ||
            generation != _mapRefreshGeneration || ActiveRoomSession is not { IsHost: false, UsesFullOptions: true } current ||
            current.Room.ChannelName != session.Room.ChannelName || current.Room.HostName != session.Room.HostName) return;
        ApplyMapCatalog(catalog);
        RefreshQuickMatchMaps();
        ApplyMapFilter();
        await UpdateReadinessMapsAsync();
    }

    private GameMapInfo? ResolveRoomMap(CnCNetRoomSession session)
    {
        if (session is { IsHost: false, UsesFullOptions: true }) return session.VerifiedMap;
        var room = session.Room;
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
            using var current = RoomMapFile.OpenForRoom(RoomMaps, room);
            if (current.Map != SelectedMap || !current.Map.SupportsMode(OptGameMode))
                throw new InvalidOperationException("所选地图与房间地图不一致，请重新选图。");
            return _cncnet.BroadcastRoomStateAsync(slots, room.MapName, EffectiveOptions(current.Map, true));
        }
        using var file = RoomMapFile.OpenSelected(RoomMaps, SelectedMap, OptGameMode);
        return _cncnet.BroadcastRoomStateAsync(slots, file.PublicName, EffectiveOptions(file.Map, true), file.Sha1);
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
        var effective = EffectiveOptions(file.Map, true);
        if (current.MatchOptions != effective)
            throw new InvalidOperationException("对局规则已改变，请重新同步并等待所有玩家准备。");
        await _cncnet.LaunchHostedMatchAsync(slots, effective, file.Map, ct: _lifetime.Token);
    }

    private async Task ToggleRoomReadyAsync()
    {
        if (_cncnet.ActiveRoom is not { IsHost: false } session || session.Room.ChannelName != MultiplayerRoomChannel)
            throw new InvalidOperationException("已离开联机房间。");
        if (session.HasPendingSeat) throw new InvalidOperationException("请等待房主确认本次席位修改。");
        RoomLaunchReadiness? ready = null;
        if (!IsRoomReady)
        {
            if (!CanPlayCurrentVersion()) return;
            if (IsLocalGameRunning()) throw new InvalidOperationException("游戏正在运行，请先退出当前对局。");
            using var file = RoomMapFile.OpenForRoom(RoomMaps, session.Room);
            if (!session.UsesFullOptions || session.MatchOptions?.RuleHash is not { Length: 64 })
                throw new InvalidOperationException("尚未收到完整房间规则，请确认双方客户端版本一致。");
#if DEBUG || DEVELOPER
            MatchRuleFiles.Load(Settings.GameDirectory, file.Map, session.MatchOptions, network: true, _activeDiagnosticOverlays);
#else
            MatchRuleFiles.Load(Settings.GameDirectory, file.Map, session.MatchOptions, network: true);
#endif
            RoomLaunchReadiness.CheckCapacity(session.Room, file.Map, session.Slots);
            ready = new RoomLaunchReadiness(session);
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
            // A leave invalidates an in-flight catalog read even on rejoining the same channel.
            if (snapshot == null) _mapRefreshGeneration++;
            // Even when the latest state is A again, a queued A → B → A or leave → rejoin cancels the old click.
            if (ReferenceEquals(ready, _guestReady))
            {
                _guestReady = snapshot?.IsReady == true ? ready?.AfterRoomChange(snapshot) : null;
                if (ready != null && _guestReady == null && snapshot is { IsHost: false } &&
                    !snapshot.Slots.Any(s => s.IsLocalPlayer && s.ReadyBlocker != RoomReadyBlocker.None))
                    LobbyError = "地图、规则、中继或席位已更新，请确认后重新准备。";
            }
            SyncRoom(_cncnet.ActiveRoom);
        });
    }

    private void OnMatchLaunchReady(IniDocument ini, NetworkMatchSessionConfig config, MultiplayerRoomInfo room) =>
        OnUi(() => _ = PlayRoomMatchAsync(ini, config, room));

    private async Task PlayRoomMatchAsync(IniDocument ini, NetworkMatchSessionConfig config, MultiplayerRoomInfo room)
    {
        var ready = _guestReady;
        // A later click must survive an older queued launch.
        var consume = ready != null && ReferenceEquals(config.GuestReady, ready);
        if (consume) _guestReady = null;
        SupportMatch? session = null;
        V3LocalTunnelBridge? bridge = null;
        try
        {
            if (_cncnet.ActiveRoom is not { } current || current.Room.ChannelName != room.ChannelName ||
                current.Room.HostName != room.HostName) return;
            session = LocalSupport?.BeginMatch(MatchDiagnostics.ForMultiplayer(IsLightCone, room, config));
            bridge = _cncnet.TakeMatchBridge(config);
            RoomLaunchReadiness.RequireLaunch(current, config, config.GuestReady, ready, IsLocalGameRunning());
            if (!CanPlayCurrentVersion())
            {
                session?.LaunchFailed();
                return;
            }
            Task game;
            using (var file = RoomMapFile.OpenForLaunch(RoomMaps, current.Room, room, ini))
            {
                RoomLaunchReadiness.CheckCapacity(current.Room, file.Map, ini);
                // Launch synchronously while the map is locked; observe the process after releasing it.
                game = PlayMatchAsync(() => _launcherService.LaunchSkirmish(ini, Settings, file.Map),
                    new MatchContext(MatchKind.Multiplayer, room.MapName, room.GameMode, LocalFaction(RoomSlots), session), bridge);
                bridge = null;
            }
            await game;
        }
        catch (Exception ex)
        {
            session?.LaunchFailed(ex);
            LobbyError = ex.Message;
        }
        finally
        {
            bridge?.Dispose();
            Exception? returnError = null;
            if (config.IsHost && !_lifetime.IsCancellationRequested)
            {
                try { await _cncnet.FinishHostedMatchAsync(config.GameId); }
                catch (Exception ex)
                {
                    returnError = ex;
                    LobbyError = $"恢复房间失败。{ex.Message}";
                }
            }
            if (consume && !_lifetime.IsCancellationRequested) SyncRoom(_cncnet.ActiveRoom);
            session?.ReturnToRoom(!_lifetime.IsCancellationRequested && _cncnet.ActiveRoom is { } active &&
                active.Room.ChannelName == room.ChannelName && active.Room.HostName == room.HostName, returnError);
        }
    }

    private bool IsLocalGameRunning() => _skirmishRunning || _hasGameProcess();

    private static bool HasRunningGameProcess()
    {
        foreach (var name in new[] { "gamemd", "gamemd-spawn", "Syringe" })
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            if (processes.Length > 0) return true;
        }
        return false;
    }
}
