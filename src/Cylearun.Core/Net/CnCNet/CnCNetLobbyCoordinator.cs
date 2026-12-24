using System.Net;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using MessagePack;
using static Cylearun.Core.Net.CnCNet.CnCNetProtocol;

namespace Cylearun.Core.Net.CnCNet;

public sealed class CnCNetRoomSession
{
    public MultiplayerRoomInfo Room { get; init; } = new();
    public bool IsHost { get; init; }
    internal RoomLaunchReadiness? LocalReady { get; set; }
    internal long HostReadyRevision { get; set; }
    internal bool IsLightCone => Room.GameVersion == RoomVersion(true);
    internal string StatePrefix => IsLightCone ? "LCMP " : "CYMP ";
    public bool IsReady => LocalReady != null;
    public CnCNetTunnelInfo? Tunnel { get; internal set; }
    public IReadOnlyList<PlayerSlot> Slots { get; internal set; } = Array.Empty<PlayerSlot>();

    internal CnCNetRoomSession Snapshot() => new()
    {
        Room = Room.Copy(), IsHost = IsHost, LocalReady = LocalReady, Tunnel = Tunnel?.Copy(),
        Slots = Slots.Select(s => s.Copy()).ToArray(), HostReadyRevision = HostReadyRevision
    };
}

public sealed class CnCNetLobbyCoordinator : IDisposable, IAsyncDisposable
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly MessagePackSerializerOptions CympOptions =
        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray);

    private readonly object gate = new();
    private readonly CnCNetIrcClient irc;
    private readonly CnCNetTunnelService service;
    private readonly int initialAdvertiseDelayMs;
    private readonly int advertiseIntervalSeconds;
    private readonly Dictionary<string, MultiplayerRoomInfo> rooms = new(IgnoreCase);
    private readonly Dictionary<string, HashSet<string>> users = new(IgnoreCase);
    private readonly Dictionary<string, CnCNetTunnelInfo> tunnels = new(IgnoreCase);
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim stateWriter = new(1);

    private CnCNetRoomSession? active;
    private V3LocalTunnelBridge? bridge;
    private NetworkMatchSessionConfig? pendingMatch;
    private string? cache;
    private int disposed;
    private bool manualDisconnect;
    private int reconnectAttempt;
    private string lastDisplayUsername = "";
    private string? lastPreferredNick;
    private CancellationTokenSource? delayedAdvertiseCts;
    private CancellationTokenSource? debouncedStateCts;
    private readonly int stateDebounceMs;
    private LaunchData? pending;
    private readonly HashSet<int> seenLaunchIds = new();
    private int lastGame;

    public string ActiveLobbyChannel { get; private set; } = CylearunChannel;
    // Local game layout only. The room snapshot carries faction IDs, never engine indices.
    public bool IsLightCone { get; set; }
    public bool IncludeOfficialYrChannels { get; private set; }
    public string CurrentNick => irc.CurrentNick;
    public bool IsConnected => irc.IsConnected;
    public CnCNetRoomSession? ActiveRoom { get { lock (gate) return active?.Snapshot(); } }
    public IReadOnlyList<MultiplayerRoomInfo> Rooms { get { lock (gate) return rooms.Values.Select(r => r.Copy()).ToArray(); } }
    public IReadOnlyList<CnCNetTunnelInfo> Tunnels { get { lock (gate) return tunnels.Values.Select(t => t.Copy()).ToArray(); } }

    public event Action<bool, string>? ConnectionStateChanged;
    public event Action<IReadOnlyList<CnCNetTunnelInfo>>? TunnelsUpdated;
    public event Action<IReadOnlyList<MultiplayerRoomInfo>>? RoomsUpdated;
    public event Action<string, string>? ChatLineAdded;
    public event Action<string, IReadOnlyList<string>>? UsersUpdated;
    public event Action<CnCNetRoomSession?>? RoomStateChanged;
    public event Action<IniDocument, NetworkMatchSessionConfig, MultiplayerRoomInfo>? MatchLaunchReady;
    public event Action<string>? JoinError;
    public event Action<bool, string>? RawIrcTraffic;

    public CnCNetLobbyCoordinator(
        CnCNetIrcClient? client = null,
        CnCNetTunnelService? tunnelService = null,
        int initialAdvertiseDelayMs = 2500,
        int advertiseIntervalSeconds = 30,
        int stateDebounceMs = 450)
    {
        irc = client ?? new();
        service = tunnelService ?? new();
        this.initialAdvertiseDelayMs = Math.Max(0, initialAdvertiseDelayMs);
        this.advertiseIntervalSeconds = Math.Max(5, advertiseIntervalSeconds);
        this.stateDebounceMs = Math.Max(0, stateDebounceMs);

        irc.RawTraffic += (outbound, line) => RawIrcTraffic?.Invoke(outbound, line);
        irc.Connected += message =>
        {
            reconnectAttempt = 0;
            ConnectionStateChanged?.Invoke(true, message);
        };
        irc.Disconnected += reason =>
        {
            lock (gate) { rooms.Clear(); users.Clear(); ResetRoom(); }
            RoomsUpdated?.Invoke(Rooms);
            RoomStateChanged?.Invoke(null);
            ConnectionStateChanged?.Invoke(false, reason);
            if (!manualDisconnect && disposed == 0 && !string.IsNullOrEmpty(lastDisplayUsername))
                _ = TryAutoReconnectAsync();
        };
        irc.ChatMessageReceived += (channel, nick, text) => ChatLineAdded?.Invoke(channel, $"<{nick}> {text}");
        irc.ChannelUsersReceived += (channel, names) => UpdateUsers(channel, names);
        irc.UserJoined += (channel, nick) => UpdateUsers(channel, null, nick);
        irc.UserParted += Part;
        irc.UserKicked += (channel, nick, _) => Part(channel, nick);
        irc.UserQuit += (nick, _) =>
        {
            string[] channels;
            lock (gate) channels = users.Where(p => p.Value.Contains(nick)).Select(p => p.Key).ToArray();
            foreach (string channel in channels) Part(channel, nick);
        };
        irc.ChannelJoinFailed += (channel, code, reason) =>
        {
            if (IgnoreCase.Equals(ActiveRoom?.Room.ChannelName, channel)) ClearRoom(channel);
            JoinError?.Invoke($"{channel} ({code}) {reason}");
        };
        irc.CtcpReceived += (target, nick, message, isNotice) => { _ = ObserveAsync(ReceiveAsync(target, nick, message)); };
        _ = MaintainAsync(lifetime.Token);
    }

    private async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception ex) { if (disposed == 0) JoinError?.Invoke(ex.Message); }
    }

    private async Task TryAutoReconnectAsync()
    {
        int[] backoffSeconds = { 3, 6, 12, 24 };
        while (!manualDisconnect && disposed == 0 && !irc.IsConnected && reconnectAttempt < backoffSeconds.Length)
        {
            int delay = backoffSeconds[reconnectAttempt++];
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delay), lifetime.Token).ConfigureAwait(false);
                if (manualDisconnect || disposed != 0 || irc.IsConnected) return;
                await ConnectAsync(lastDisplayUsername, lastPreferredNick, cache, IncludeOfficialYrChannels, lifetime.Token).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // Continue backoff retries
            }
        }
    }

    private async Task MaintainAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(advertiseIntervalSeconds));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                bool changed = false;
                lock (gate)
                {
                    var cutoff = DateTime.UtcNow.AddSeconds(-90);
                    foreach (var key in rooms.Where(p => p.Value.LastUpdatedUtc < cutoff).Select(p => p.Key).ToArray())
                        changed |= rooms.Remove(key);
                }
                if (changed) RoomsUpdated?.Invoke(Rooms);
                if (ActiveRoom is { IsHost: true } host)
                    await ObserveAsync(AdvertiseAsync(host.Room)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public async Task ConnectAsync(
        string displayUsername,
        string? preferredIrcNick,
        string? tunnelCachePath,
        bool includeOfficialYrChannels = false,
        CancellationToken ct = default)
    {
        manualDisconnect = false;
        lastDisplayUsername = displayUsername;
        lastPreferredNick = preferredIrcNick;
        cache = tunnelCachePath;
        IncludeOfficialYrChannels = includeOfficialYrChannels;
        if (!includeOfficialYrChannels) ActiveLobbyChannel = CylearunChannel;

        var refresh = ObserveAsync(RefreshTunnelsAsync(cache, ct));
        await irc.ConnectAsync(SanitizeIrcNickname(displayUsername, preferredIrcNick), DefaultGameVersion, ct).ConfigureAwait(false);

        await irc.JoinChannelAsync(CylearunChannel).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await irc.JoinChannelAsync(CylearunGamesChannel).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        if (includeOfficialYrChannels)
        {
            await irc.JoinChannelAsync(YrChatChannel, YrChatChannelKey).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await irc.JoinChannelAsync(YrGamesChannel).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        await refresh.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    public async Task SetDiagnosticOfficialChannelEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        IncludeOfficialYrChannels = enabled;
        if (!irc.IsConnected)
        {
            if (!enabled) ActiveLobbyChannel = CylearunChannel;
            return;
        }

        if (enabled)
        {
            await irc.JoinChannelAsync(YrChatChannel, YrChatChannelKey).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await irc.JoinChannelAsync(YrGamesChannel).ConfigureAwait(false);
        }
        else
        {
            if (ActiveLobbyChannel == YrChatChannel) ActiveLobbyChannel = CylearunChannel;
            await irc.PartChannelAsync(YrChatChannel).ConfigureAwait(false);
            await irc.PartChannelAsync(YrGamesChannel).ConfigureAwait(false);
        }
    }

    public async Task DisconnectUserAsync(string? quitMessage = null)
    {
        manualDisconnect = true;
        await LeaveActiveRoomAsync().ConfigureAwait(false);
        await irc.DisconnectAsync(quitMessage).ConfigureAwait(false);
    }

    public async Task RefreshTunnelsAsync(string? cachePath = null, CancellationToken ct = default)
    {
        var list = await service.FetchAndPingTunnelsAsync(cachePath ?? cache, ct: ct).ConfigureAwait(false);
        lock (gate)
        {
            tunnels.Clear();
            foreach (var t in list) tunnels[t.EndpointKey] = t;
            foreach (var room in rooms.Values) ResolveTunnel(room, tunnels);
            if (active != null) active.Tunnel = tunnels.GetValueOrDefault(active.Room.TunnelAddress) ?? active.Tunnel;
        }
        TunnelsUpdated?.Invoke(Tunnels);
        RoomsUpdated?.Invoke(Rooms);
    }

    public void SetActiveLobbyChannel(string channel)
    {
        if (channel != CylearunChannel && channel != YrChatChannel)
            throw new ArgumentException("Unsupported lobby channel.", nameof(channel));
        ActiveLobbyChannel = channel;
    }

    public Task SendLobbyChatAsync(string channel, string text)
    {
        SetActiveLobbyChannel(channel);
        return irc.SendChatAsync(channel, text);
    }

    private CnCNetRoomSession RequireRoom(bool host = false)
    {
        var session = ActiveRoom ?? throw new InvalidOperationException("No active room.");
        if (host && !session.IsHost) throw new InvalidOperationException("Only the room host can do this.");
        return session;
    }

    public Task SendRoomChatAsync(string text) => irc.SendChatAsync(RequireRoom().Room.ChannelName, text);

    private void RequireMatchingEngine(CnCNetRoomSession session)
    {
        if (session.IsLightCone != IsLightCone)
            throw new InvalidOperationException("房间与本机的游戏版本不一致，请退出房间后重新选择。");
    }

    private void CancelDelayedAdvertise()
    {
        CancellationTokenSource? adv;
        CancellationTokenSource? state;
        lock (gate)
        {
            adv = delayedAdvertiseCts;
            delayedAdvertiseCts = null;
            state = debouncedStateCts;
            debouncedStateCts = null;
        }
        try { adv?.Cancel(); } catch (ObjectDisposedException) { }
        try { state?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Transfers ownership of this launch's local V3 relay to the game until it exits.
    /// V2 games communicate with the tunnel directly.</summary>
    public V3LocalTunnelBridge? TakeMatchBridge(NetworkMatchSessionConfig config)
    {
        lock (gate)
        {
            if (active == null || pendingMatch == null || !ReferenceEquals(config, pendingMatch))
                throw new InvalidOperationException("对局已变更，请重新准备。");
            RequireMatchingEngine(active);
            var result = bridge;
            bridge = null;
            pendingMatch = null;
            return result;
        }
    }

    private void ResetRoom()
    {
        CancelDelayedAdvertise();
        active = null;
        pending = null;
        seenLaunchIds.Clear();
        lastGame = 0;
        bridge?.Dispose();
        bridge = null;
        pendingMatch = null;
    }

    private void ClearRoom(string channel)
    {
        lock (gate)
        {
            if (!IgnoreCase.Equals(active?.Room.ChannelName, channel)) return;
            ResetRoom();
            users.Remove(channel);
        }
        RoomStateChanged?.Invoke(null);
    }

    private void Part(string channel, string nick)
    {
        if (IgnoreCase.Equals(nick, CurrentNick))
        {
            ClearRoom(channel);
            lock (gate) users.Remove(channel);
            UsersUpdated?.Invoke(channel, Array.Empty<string>());
            return;
        }
        UpdateUsers(channel, null, nick, true);
        var session = ActiveRoom;
        if (session != null && IgnoreCase.Equals(channel, session.Room.ChannelName) && IgnoreCase.Equals(nick, session.Room.HostName))
        {
            ClearRoom(channel);
            _ = ObserveAsync(irc.PartChannelAsync(channel));
        }
    }

    private void UpdateUsers(string channel, IReadOnlyList<string>? names, string? nick = null, bool remove = false)
    {
        string[] snapshot;
        bool broadcastRoster = false;
        CnCNetRoomSession? session = null;
        lock (gate)
        {
            if (!users.TryGetValue(channel, out var set)) users[channel] = set = new(IgnoreCase);
            if (names != null) { set.Clear(); set.UnionWith(names); }
            else if (remove) set.Remove(nick!);
            else set.Add(nick!);
            snapshot = set.OrderBy(n => n, IgnoreCase).ToArray();
            if (active != null && IgnoreCase.Equals(channel, active.Room.ChannelName))
            {
                var room = active.Room;
                if (active.IsHost && !set.SetEquals(room.PlayerNames))
                {
                    active.HostReadyRevision++;
                    // A guest already in the first NAMES response may have no subsequent JOIN.
                    broadcastRoster = active.IsLightCone && names != null;
                }
                room.PlayerNames = snapshot.OrderByDescending(n => IgnoreCase.Equals(n, room.HostName)).ToArray();
                room.CurrentPlayers = snapshot.Length;
                var slots = active.Slots.Where(s => s.State != SlotState.Human || set.Contains(s.Username)).ToList();
                foreach (string name in room.PlayerNames)
                {
                    if (slots.Any(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, name))) continue;
                    var player = new PlayerSlot { State = SlotState.Human, Username = name, ColorIndex = -1,
                        IsHost = IgnoreCase.Equals(name, room.HostName), IsLocalPlayer = IgnoreCase.Equals(name, CurrentNick) };
                    int seat = slots.FindIndex(s => s.State == SlotState.Empty);
                    // IRC only counts humans. Keep new arrivals inside the eight seats shared by CYMP and the UI.
                    if (seat < 0 && slots.Count >= SpawnIniBuilder.MaxPlayers)
                        seat = slots.FindLastIndex(s => s.State == SlotState.Bot);
                    if (seat < 0) slots.Add(player);
                    else slots[seat] = player;
                    // Choose after replacing a bot so its color is available to the new human.
                    if (active.IsLightCone)
                        player.ColorIndex = Enumerable.Range(0, YrColorPalette.Colors.Count)
                            .First(c => !slots.Any(s => s.State != SlotState.Empty && s.ColorIndex == c));
                }
                active.Slots = slots;
                session = active.Snapshot();
            }
        }
        UsersUpdated?.Invoke(channel, snapshot);
        if (session == null) return;
        RoomStateChanged?.Invoke(session);
        if (session.IsHost && (broadcastRoster || (nick != null && !IgnoreCase.Equals(nick, CurrentNick))))
            _ = ObserveAsync(SendStateAsync(session));
    }

    private Task AdvertiseAsync(MultiplayerRoomInfo room, bool closed = false)
    {
        string targetChannel = room.IsOfficialYrChannel ? YrGamesChannel : CylearunGamesChannel;
        string payload = BuildCtcpGame(room.GameVersion, room.MaxPlayers, room.ChannelName, room.RoomName, room.IsLocked,
            room.HasPassword, closed, room.PlayerNames, room.MapName, room.GameMode, room.TunnelAddress,
            room.SkillLevel, room.MapSha1, difficulty: room.Difficulty);
        return irc.SendCtcpNoticeAsync(targetChannel, payload, coalesceKey: "adv:" + room.ChannelName);
    }

    private void ScheduleInitialAdvertise(MultiplayerRoomInfo room)
    {
        CancellationTokenSource? previous;
        lock (gate)
        {
            previous = delayedAdvertiseCts;
            delayedAdvertiseCts = null;
        }
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }

        if (initialAdvertiseDelayMs <= 0)
        {
            _ = ObserveAsync(AdvertiseAsync(room));
            return;
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        lock (gate) delayedAdvertiseCts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(initialAdvertiseDelayMs, cts.Token).ConfigureAwait(false);
                var current = ActiveRoom;
                if (current is { IsHost: true } && IgnoreCase.Equals(current.Room.ChannelName, room.ChannelName))
                    await AdvertiseAsync(current.Room).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (disposed == 0) JoinError?.Invoke(ex.Message); }
            finally
            {
                lock (gate) { if (ReferenceEquals(delayedAdvertiseCts, cts)) delayedAdvertiseCts = null; }
                cts.Dispose();
            }
        });
    }

    public async Task CreateRoomAsync(string roomName, int maxPlayers, string? customPassword, CnCNetTunnelInfo? tunnel,
        string mapName, string mapSha1, string gameMode, CancellationToken ct = default)
    {
        if (maxPlayers is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(maxPlayers));
        bool officialYr = ActiveLobbyChannel == YrChatChannel && IncludeOfficialYrChannels;
        string channel = GenerateGameChannelName(officialYr: officialYr);
        var room = new MultiplayerRoomInfo
        {
            RoomId = channel, ChannelName = channel, RoomName = roomName, HostName = CurrentNick,
            PlayerNames = new[] { CurrentNick }, MaxPlayers = maxPlayers, HasPassword = !string.IsNullOrWhiteSpace(customPassword),
            MapName = mapName, MapSha1 = mapSha1, GameMode = gameMode, GameVersion = RoomVersion(IsLightCone),
            IsOfficialYrChannel = officialYr, TunnelAddress = tunnel?.EndpointKey ?? "[DYN]",
            IsDynamicTunnel = tunnel == null, TunnelName = tunnel?.Name ?? "", PingMs = tunnel?.PingMs ?? -1
        };
        await EnterAsync(new() { Room = room, IsHost = true, Tunnel = tunnel?.Copy() }, customPassword, ct).ConfigureAwait(false);
    }

    public async Task JoinRoomAsync(MultiplayerRoomInfo room, string? customPassword = null, CancellationToken ct = default)
    {
        if (room.GameVersion != RoomVersion(IsLightCone))
        {
            JoinError?.Invoke("房间与本机的游戏版本不一致，无法加入。");
            return;
        }
        if (room.IsLocked || room.CurrentPlayers >= room.MaxPlayers || (room.HasPassword && string.IsNullOrWhiteSpace(customPassword)))
        {
            JoinError?.Invoke("Room locked, full or missing password.");
            return;
        }
        CnCNetTunnelInfo? tunnel;
        lock (gate) tunnel = tunnels.GetValueOrDefault(room.TunnelAddress);
        await EnterAsync(new() { Room = room.Copy(), Tunnel = tunnel }, customPassword, ct).ConfigureAwait(false);
    }

    private async Task EnterAsync(CnCNetRoomSession session, string? password, CancellationToken ct)
    {
        var room = session.Room;
        string channel = room.ChannelName;
        if (!IsValidGameRoomChannelName(channel) ||
            new[] { YrChatChannel, YrGamesChannel, CylearunChannel, CylearunGamesChannel }.Contains(channel, IgnoreCase))
            throw new ArgumentException("Invalid room channel.");
        string key = room.HasPassword ? password! : DeriveDefaultChannelKey(channel);
        if (key.Any(char.IsWhiteSpace) || key.Contains(',')) throw new ArgumentException("Invalid channel key.");
        await LeaveActiveRoomAsync(ct).ConfigureAwait(false);
        lock (gate) active = session;
        try
        {
            await irc.JoinChannelAsync(channel, key).ConfigureAwait(false);
            if (session.IsHost)
            {
                await irc.SendQueuedAsync($"MODE {channel} +ntkl {key} {room.MaxPlayers}", coalesceKey: "mode:" + channel, ct: ct).ConfigureAwait(false);
                if (room.IsOfficialYrChannel)
                    await irc.SendQueuedAsync($"TOPIC {channel} :{ProtocolRevision};{DefaultGameId}", coalesceKey: "topic:" + channel, ct: ct).ConfigureAwait(false);
                if (ActiveRoom?.Room.ChannelName == channel)
                    ScheduleInitialAdvertise(room);
            }
            RoomStateChanged?.Invoke(ActiveRoom);
        }
        catch { ClearRoom(channel); throw; }
    }

    public async Task LeaveActiveRoomAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (ActiveRoom is not { } session) return;
        ClearRoom(session.Room.ChannelName);
        try
        {
            if (session.IsHost) await AdvertiseAsync(session.Room, true).ConfigureAwait(false);
        }
        finally { await irc.PartChannelAsync(session.Room.ChannelName).ConfigureAwait(false); }
    }

    public Task ToggleReadyAsync()
    {
        var current = RequireRoom();
        return SetGuestReadyAsync(current.IsReady ? null : new RoomLaunchReadiness(current.Room));
    }

    private Task SendReadyAsync(CnCNetRoomSession session)
    {
        // Legacy CY clients can enter an IRC channel without checking its advertised version.
        string command = session.IsLightCone ? "LCREADY " : "READY ";
        return irc.SendCtcpNoticeAsync(session.Room.ChannelName, command + (session.IsReady ? "1" : "0"),
            coalesceKey: "ready:" + session.Room.ChannelName);
    }

    public async Task SetGuestReadyAsync(RoomLaunchReadiness? ready)
    {
        CnCNetRoomSession session;
        lock (gate)
        {
            var current = active ?? throw new InvalidOperationException("No room.");
            if (ready != null) RequireMatchingEngine(current);
            if (current.IsHost || (ready != null && !ready.Matches(current)))
                throw new InvalidOperationException("房间或地图已改变，请重新准备。");
            current.LocalReady = ready;
            foreach (var slot in current.Slots.Where(x => x.IsLocalPlayer)) slot.IsReady = current.IsReady;
            session = current.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        try { await SendReadyAsync(session).ConfigureAwait(false); }
        catch
        {
            lock (gate)
            {
                if (active != null && ready != null && ReferenceEquals(ready, active.LocalReady))
                {
                    active.LocalReady = null;
                    foreach (var slot in active.Slots.Where(x => x.IsLocalPlayer)) slot.IsReady = false;
                }
            }
            throw;
        }
    }

    public async Task ToggleLockAsync()
    {
        var session = RequireRoom(true);
        bool locked = !session.Room.IsLocked;
        await irc.SendQueuedAsync($"MODE {session.Room.ChannelName} {(locked ? "+i" : "-i")}",
            coalesceKey: "lock:" + session.Room.ChannelName).ConfigureAwait(false);
        lock (gate)
        {
            if (active?.Room.ChannelName != session.Room.ChannelName) return;
            active.Room.IsLocked = locked;
            session = active.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        await SendStateAsync(session).ConfigureAwait(false);
    }

    public Task ChangeTunnelAsync(CnCNetTunnelInfo tunnel)
    {
        CnCNetRoomSession session;
        lock (gate)
        {
            if (active is not { IsHost: true }) throw new InvalidOperationException("Host required.");
            active.Tunnel = tunnel.Copy();
            active.Room.TunnelAddress = tunnel.EndpointKey;
            active.Room.TunnelName = tunnel.Name;
            active.Room.PingMs = tunnel.PingMs;
            active.Room.IsDynamicTunnel = false;
            session = active.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        return SendStateAsync(session);
    }

    public Task BroadcastRoomStateAsync(IReadOnlyList<PlayerSlot> slots, string mapName, string gameMode,
        string? mapSha1 = null)
    {
        if (slots.Count > 8) throw new ArgumentOutOfRangeException(nameof(slots));
        CnCNetRoomSession session;
        lock (gate)
        {
            if (active is not { IsHost: true }) throw new InvalidOperationException("Host required.");
            if (users.TryGetValue(active.Room.ChannelName, out var present) &&
                !present.SetEquals(slots.Where(s => s.State == SlotState.Human).Select(s => s.Username)))
                throw new InvalidOperationException("房间成员已变更，请核对席位后重新设置。");
            var nextSha1 = mapSha1 ?? (mapName == active.Room.MapName ? active.Room.MapSha1 : "");
            var sameMap = active.Room.MapName == mapName && IgnoreCase.Equals(active.Room.MapSha1, nextSha1);
            if (!sameMap) active.HostReadyRevision++;
            // UI edits may have been queued before the most recent READY notice.
            var edited = slots.Select(s => s.Copy()).ToArray();
            foreach (var human in edited.Where(s => s.State == SlotState.Human))
                human.IsReady = sameMap && active.Slots.Any(s => s.State == SlotState.Human &&
                    IgnoreCase.Equals(s.Username, human.Username) && s.IsReady);
            active.Slots = edited;
            active.Room.MapSha1 = nextSha1;
            active.Room.MapName = mapName;
            active.Room.GameMode = gameMode;
            session = active.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        return SendStateAsync(session);
    }

    [MessagePackObject]
    public sealed class CympSeat
    {
        [Key(0)] public int S { get; set; }
        [Key(1)] public string N { get; set; } = "";
        [Key(2)] public string F { get; set; } = "random";
        [Key(3)] public int C { get; set; }
        [Key(4)] public int P { get; set; }
        [Key(5)] public int T { get; set; }
        [Key(6)] public int D { get; set; }
        [Key(7)] public string B { get; set; } = "";
        [Key(8)] public bool R { get; set; }
        [Key(9)] public string Clan { get; set; } = "";
        [Key(10)] public string Title { get; set; } = "";
    }

    [MessagePackObject]
    public sealed class CympLaunchData
    {
        [Key(0)] public int Id { get; set; }
        [Key(1)] public int Seed { get; set; }
        [Key(2)] public string Map { get; set; } = "";
        [Key(3)] public string Mode { get; set; } = "";
        [Key(4)] public int Credits { get; set; }
        [Key(5)] public int UnitCount { get; set; }
        [Key(6)] public int Fps { get; set; }
        [Key(7)] public bool FastGame { get; set; }
        [Key(8)] public bool Crate { get; set; }
        [Key(9)] public bool FreeRadar { get; set; }
        [Key(10)] public bool AllyInGame { get; set; }
        [Key(11)] public bool BuildOnAlly { get; set; }
        [Key(12)] public bool AutoRepair { get; set; }
        [Key(13)] public bool MultiEngineer { get; set; }
        [Key(14)] public bool WarFog { get; set; }
        [Key(15)] public bool HideLocation { get; set; }
        [Key(16)] public bool DayNight { get; set; }
        [Key(17)] public bool ExtremeWeather { get; set; }
        [Key(18)] public string BattleTime { get; set; } = "10:00";
    }

    [MessagePackObject]
    public sealed class CympState
    {
        [Key(0)] public string Map { get; set; } = "";
        [Key(1)] public string Mode { get; set; } = "";
        [Key(2)] public string Tunnel { get; set; } = "";
        [Key(3)] public bool Locked { get; set; }
        [Key(4)] public CympSeat[] Slots { get; set; } = Array.Empty<CympSeat>();
        [Key(5)] public CympLaunchData? Launch { get; set; }
        [Key(6)] public byte[]? MapSha1 { get; set; }
    }

    private sealed record LaunchData(int Id, int Seed, GameMatchOptions Options, string Map,
        RoomLaunchReadiness? LocalReady = null);

    private Task SendStateAsync(CnCNetRoomSession session)
    {
        if (stateDebounceMs <= 0)
        {
            _ = ObserveAsync(WriteRoomUpdateAsync(session.Room.ChannelName, lifetime.Token));
            return Task.CompletedTask;
        }

        CancellationTokenSource? previous;
        CancellationTokenSource cts;
        lock (gate)
        {
            previous = debouncedStateCts;
            cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            debouncedStateCts = cts;
        }
        try { previous?.Cancel(); } catch (ObjectDisposedException) { }

        // Trailing debounce: rapid host UI clicks coalesce into ONE CYMP packet + ONE delayed directory ad.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(stateDebounceMs, cts.Token).ConfigureAwait(false);
                await WriteRoomUpdateAsync(session.Room.ChannelName, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (disposed == 0) JoinError?.Invoke(ex.Message); }
            finally
            {
                lock (gate) { if (ReferenceEquals(debouncedStateCts, cts)) debouncedStateCts = null; }
                cts.Dispose();
            }
        });

        return Task.CompletedTask;
    }

    private async Task WriteRoomUpdateAsync(string channel, CancellationToken ct)
    {
        // Never enqueue an ordinary snapshot between a launch CYMP and START.
        // Release as soon as queued so subsequent edits can still coalesce.
        await stateWriter.WaitAsync(ct).ConfigureAwait(false);
        Task notice;
        try
        {
            var current = ActiveRoom;
            if (current is not { IsHost: true } || !IgnoreCase.Equals(current.Room.ChannelName, channel)) return;
            notice = WriteStateAsync(current, null, ct);
            ScheduleInitialAdvertise(current.Room);
        }
        finally { stateWriter.Release(); }
        await notice.ConfigureAwait(false);
    }

    private bool IsCurrent(CnCNetRoomSession session)
    {
        lock (gate) return active?.Room.ChannelName == session.Room.ChannelName && disposed == 0;
    }

    private Task WriteStateAsync(CnCNetRoomSession session, LaunchData? launch, CancellationToken ct)
    {
        var room = session.Room;
        var state = new CympState
        {
            Map = room.MapName,
            // Append the 20 raw bytes to keep CYMP within a single IRC notice.
            MapSha1 = room.MapSha1 is { Length: 40 } && room.MapSha1.All(Uri.IsHexDigit)
                ? Convert.FromHexString(room.MapSha1) : null,
            Mode = room.GameMode,
            Tunnel = room.TunnelAddress,
            Locked = room.IsLocked,
            Slots = session.Slots.Select(s => new CympSeat
            {
                S = (int)s.State, N = s.Username, F = s.FactionId, C = s.ColorIndex, P = s.SpawnLocation,
                T = (int)s.Team, D = (int)s.Difficulty, B = s.BotStyle, R = s.IsReady, Clan = s.Clan, Title = s.Title
            }).ToArray(),
            Launch = launch == null ? null : new CympLaunchData
            {
                Id = launch.Id, Seed = launch.Seed, Map = launch.Map, Mode = launch.Options.GameMode,
                Credits = launch.Options.Credits, UnitCount = launch.Options.UnitCount,
                Fps = launch.Options.Fps, FastGame = launch.Options.FastGame, Crate = launch.Options.Crate,
                FreeRadar = launch.Options.FreeRadar, AllyInGame = launch.Options.AllyInGame,
                BuildOnAlly = launch.Options.BuildOnAlly, AutoRepair = launch.Options.AutoRepair,
                MultiEngineer = launch.Options.MultiEngineer, WarFog = launch.Options.WarFog,
                HideLocation = launch.Options.HideLocation, DayNight = launch.Options.DayNight,
                ExtremeWeather = launch.Options.ExtremeWeather, BattleTime = launch.Options.BattleTime
            }
        };

        var payload = MessagePackSerializer.Serialize(state, CympOptions);
        var b64 = Convert.ToBase64String(payload);
        ct.ThrowIfCancellationRequested();
        if (!IsCurrent(session)) throw new InvalidOperationException("Room has changed.");
        return irc.SendCtcpNoticeAsync(room.ChannelName, session.StatePrefix + b64,
            coalesceKey: launch == null ? "state:" + room.ChannelName : null);
    }

    private async Task ReceiveAsync(string channel, string nick, string message)
    {
        if (IgnoreCase.Equals(channel, YrGamesChannel) || IgnoreCase.Equals(channel, CylearunGamesChannel))
        {
            lock (gate)
            {
                if (!TryParseCtcpGame(nick, message, tunnels, out var room, out bool closed) || room == null) return;
                if (rooms.TryGetValue(room.ChannelName, out var prior) && !IgnoreCase.Equals(prior.HostName, nick)) return;
                room.IsOfficialYrChannel = IgnoreCase.Equals(channel, YrGamesChannel);
                if (closed) rooms.Remove(room.ChannelName);
                else rooms[room.ChannelName] = room;
            }
            RoomsUpdated?.Invoke(Rooms);
            return;
        }

        CnCNetRoomSession session;
        LaunchData? launch = null;
        bool cancelReady = false;
        lock (gate)
        {
            if (active == null || !IgnoreCase.Equals(channel, active.Room.ChannelName)) return;
            if (active.IsLightCone ? message is "LCREADY 1" or "LCREADY 0" : message is "READY 1" or "READY 0")
            {
                foreach (var s in active.Slots.Where(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, nick)))
                {
                    if (active.IsHost && s.IsReady != message.EndsWith('1')) active.HostReadyRevision++;
                    s.IsReady = message.EndsWith('1');
                }
            }
            else
            {
                if (active.IsHost || !IgnoreCase.Equals(nick, active.Room.HostName)) return;
                if (message.StartsWith(active.StatePrefix, StringComparison.Ordinal))
                {
                    var bytes = Convert.FromBase64String(message[active.StatePrefix.Length..]);
                    var state = MessagePackSerializer.Deserialize<CympState>(bytes, CympOptions);
                    if (state == null || state.Slots.Length > 8) return;
                    // A later full snapshot supersedes the old launch, even for a
                    // same-name map. A replay cannot make the old launch pending again.
                    if (state.Launch != null && !seenLaunchIds.Add(state.Launch.Id)) return;
                    pending = null;
                    var slots = state.Slots.Select(s => new PlayerSlot
                    {
                        State = (SlotState)s.S, Username = s.N, FactionId = s.F, ColorIndex = s.C, SpawnLocation = s.P,
                        Team = (PlayerTeam)s.T, Difficulty = (BotDifficulty)s.D, BotStyle = s.B, IsReady = s.R,
                        Clan = s.Clan, Title = s.Title,
                        IsHost = (SlotState)s.S == SlotState.Human && IgnoreCase.Equals(nick, s.N),
                        IsLocalPlayer = (SlotState)s.S == SlotState.Human && IgnoreCase.Equals(CurrentNick, s.N)
                    }).ToArray();
                    active.Slots = slots;
                    active.Room.MapName = state.Map;
                    active.Room.MapSha1 = state.MapSha1 is { Length: 20 }
                        ? Convert.ToHexString(state.MapSha1).ToLowerInvariant() : "";
                    active.Room.GameMode = state.Mode;
                    active.Room.IsLocked = state.Locked;
                    active.Room.TunnelAddress = state.Tunnel;
                    active.Room.IsDynamicTunnel = state.Tunnel == "[DYN]";
                    active.Tunnel = tunnels.GetValueOrDefault(state.Tunnel);
                    ResolveTunnel(active.Room, tunnels);
                    // The host can revoke but never grant local readiness. A → B → A may
                    // have been coalesced into a single snapshot for the original map.
                    cancelReady = active.LocalReady != null && (!active.LocalReady.Matches(active) ||
                        (state.Launch == null && !slots.Any(s => s.IsLocalPlayer && s.IsReady)));
                    if (cancelReady) active.LocalReady = null;
                    foreach (var s in slots.Where(s => s.IsLocalPlayer)) s.IsReady = active.IsReady;
                    if (state.Launch != null)
                    {
                        pending = new LaunchData(state.Launch.Id, state.Launch.Seed, new GameMatchOptions
                        {
                            GameMode = state.Launch.Mode, Credits = state.Launch.Credits,
                            UnitCount = state.Launch.UnitCount, Fps = state.Launch.Fps,
                            FastGame = state.Launch.FastGame, Crate = state.Launch.Crate,
                            FreeRadar = state.Launch.FreeRadar, AllyInGame = state.Launch.AllyInGame,
                            BuildOnAlly = state.Launch.BuildOnAlly, AutoRepair = state.Launch.AutoRepair,
                            MultiEngineer = state.Launch.MultiEngineer, WarFog = state.Launch.WarFog,
                            HideLocation = state.Launch.HideLocation, DayNight = state.Launch.DayNight,
                            ExtremeWeather = state.Launch.ExtremeWeather, BattleTime = state.Launch.BattleTime
                        }, state.Launch.Map, active.LocalReady);
                    }
                }
                else if (message.StartsWith("STARTV2 ", StringComparison.Ordinal) ||
                         message.StartsWith("STARTV3 ", StringComparison.Ordinal) ||
                         message.StartsWith("CYSTARTV3 ", StringComparison.Ordinal))
                {
                    if (!int.TryParse(message.Split(' ', ';')[1], out int id) || id <= 0 || id == lastGame) return;
                    RequireMatchingEngine(active);
                    if ((active.IsLightCone || !active.Room.IsOfficialYrChannel) && pending?.Id != id)
                        throw new InvalidDataException("缺少匹配的开局快照，请等待房主重新开始。");
                    if (pending != null && pending.Id != id) return;
                    launch = pending ?? new LaunchData(id, id, new GameMatchOptions { GameMode = active.Room.GameMode },
                        active.Room.MapName, active.LocalReady);
                    pending = null;
                    lastGame = id;
                    if (launch.LocalReady == null || !ReferenceEquals(launch.LocalReady, active.LocalReady))
                        throw new InvalidOperationException("这次开局未在本机准备，请等待房主重新开始。");
                }
                else return;
            }
            session = active.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        if (cancelReady) await SendReadyAsync(session).ConfigureAwait(false);
        if (launch != null)
            await PrepareAsync(session, launch, message, lifetime.Token).ConfigureAwait(false);
    }

    private void ValidateHostedLaunch(CnCNetRoomSession launch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            RequireMatchingEngine(launch);
            if (disposed != 0 || active is not { IsHost: true } || active.Room.ChannelName != launch.Room.ChannelName ||
                active.HostReadyRevision != launch.HostReadyRevision || active.Room.MapName != launch.Room.MapName ||
                !IgnoreCase.Equals(active.Room.MapSha1, launch.Room.MapSha1))
                throw new InvalidOperationException("房间或玩家准备状态已变更，请重新开始。");
            var names = launch.Slots.Where(s => s.State == SlotState.Human).Select(s => s.Username).ToHashSet(IgnoreCase);
            if (!names.SetEquals(active.Room.PlayerNames) ||
                !names.SetEquals(active.Slots.Where(s => s.State == SlotState.Human).Select(s => s.Username)))
                throw new InvalidOperationException("房间成员已变更，请确认后重新开始。");
            RoomLaunchReadiness.RequireGuests(CurrentNick, active.Slots);
        }
    }

    public async Task LaunchHostedMatchAsync(IReadOnlyList<PlayerSlot> slots, GameMatchOptions options, GameMapInfo? map,
        int? randomSeed = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = RequireRoom(true);
        var tunnel = session.Tunnel ?? Tunnels.FirstOrDefault(t => t.Version == 3 && t.PingMs > 0)
            ?? throw new InvalidOperationException("No reachable V3 tunnel.");
        if (slots.Count > 8) throw new ArgumentOutOfRangeException(nameof(slots));
        session.Slots = slots.Select(s => s.Copy()).ToArray();
        var humans = session.Slots.Where(s => s.State == SlotState.Human).ToArray();
        var names = humans.Select(s => s.DisplayName).ToArray();
        if (!names.Contains(CurrentNick, IgnoreCase) || names.Distinct(IgnoreCase).Count() != names.Length ||
            names.Length > session.Room.MaxPlayers || names.Any(n => n.Any(c => char.IsControl(c) || c == ';')))
            throw new InvalidOperationException("Use unique IRC nicknames for all human players.");
        ValidateHostedLaunch(session, ct);
        foreach (var human in humans) human.IsReady = !IgnoreCase.Equals(human.Username, CurrentNick);
        session.Tunnel = tunnel;
        session.Room.TunnelAddress = tunnel.EndpointKey;
        session.Room.IsDynamicTunnel = false;
        // CYMP and the host's spawn.ini must use the same options across the network awaits.
        var launch = new LaunchData(Random.Shared.Next(1, int.MaxValue), randomSeed ?? Random.Shared.Next(),
            options.Copy(), map?.DisplayName ?? "");
        string start;
        if (tunnel.Version == 3)
        {
            start = "STARTV3 " + launch.Id + string.Concat(names.Select(n => $";{CalculateV3PlayerId(n)};{n};{tunnel.EndpointKey}"));
        }
        else
        {
            var ports = await service.RequestV2PortsAsync(tunnel, humans.Length, ct).ConfigureAwait(false);
            start = "STARTV2 " + launch.Id + string.Concat(names.Select((n, i) => $";{n};{tunnel.Address}:{ports[i]}"));
        }
        await stateWriter.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteStateAsync(session, launch, ct).ConfigureAwait(false);
            await PrepareAsync(session, launch, start, ct).ConfigureAwait(false);
        }
        finally { stateWriter.Release(); }
    }

    private async Task PrepareAsync(CnCNetRoomSession session, LaunchData launch, string start, CancellationToken ct)
    {
        var tunnel = session.Tunnel ?? throw new InvalidOperationException("Tunnel missing from master list.");
        var fields = start[(start.IndexOf(' ') + 1)..].Split(';');
        bool v3 = !start.StartsWith("STARTV2 ", StringComparison.Ordinal);
        var humans = session.Slots.Where(s => s.State == SlotState.Human).ToDictionary(s => s.DisplayName, IgnoreCase);
        int stride = v3 ? 3 : 2;
        if (fields.Length != 1 + stride * humans.Count || !humans.TryGetValue(CurrentNick, out var local) ||
            tunnel.Version != (v3 ? 3 : 2)) throw new InvalidDataException("Mismatched start message.");
        var seen = new HashSet<string>(IgnoreCase);
        for (int i = 1; i < fields.Length; i += stride)
        {
            string name = fields[i + stride - 2];
            string address = fields[i + stride - 1];
            if (!seen.Add(name) || !humans.TryGetValue(name, out var s)) throw new InvalidDataException("Invalid player.");
            s.IsLocalPlayer = s == local;
            s.RemoteIp = "0.0.0.0";
            if (v3)
            {
                if (!IgnoreCase.Equals(address, tunnel.EndpointKey) || !uint.TryParse(fields[i], out uint id) || id == 0)
                    throw new InvalidDataException("Invalid V3 endpoint.");
                s.V3TunnelPlayerId = id;
                s.RemotePort = seen.Count;
            }
            else
            {
                var pair = address.Split(':');
                if (pair.Length != 2 || !IgnoreCase.Equals(pair[0], tunnel.Address) ||
                    !ushort.TryParse(pair[1], out ushort port) || port == 0) throw new InvalidDataException("Invalid V2 port.");
                s.RemotePort = port;
            }
        }

        var ip = await CnCNetTunnelService.ResolveAsync(tunnel.Address, ct).ConfigureAwait(false);
        V3LocalTunnelBridge? next = null;
        try
        {
            if (v3)
            {
                if (humans.Values.Select(s => s.V3TunnelPlayerId).Distinct().Count() != humans.Count)
                    throw new InvalidDataException("Duplicate V3 player ID.");
                next = new V3LocalTunnelBridge(local.V3TunnelPlayerId, new IPEndPoint(ip, tunnel.Port),
                    humans.Values.Select(s => (s.V3TunnelPlayerId, (ushort)s.RemotePort)));
                next.Start();
            }
            var config = new NetworkMatchSessionConfig
            {
                LocalPlayerName = CurrentNick, IsHost = session.IsHost, GameId = launch.Id, GuestReady = launch.LocalReady,
                LocalPort = local.RemotePort, TunnelIp = v3 ? "127.0.0.1" : ip.ToString(),
                TunnelPort = next?.LocalBridgePort ?? tunnel.Port
            };
            var map = new GameMapInfo { DisplayName = launch.Map, IsLightCone = session.IsLightCone };
            var ini = SpawnIniBuilder.BuildMatchIni(session.Slots, launch.Options, map,
                randomSeed: launch.Seed, networkSession: config);
            if (ini.Sections.SelectMany(s => s.Entries).Any(e => e.Value.Any(char.IsControl)))
                throw new InvalidDataException("Invalid control character in match settings.");
            ct.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (active?.Room.ChannelName != session.Room.ChannelName || disposed != 0) return;
                if (active.Room.MapName != session.Room.MapName || !IgnoreCase.Equals(active.Room.MapSha1, session.Room.MapSha1))
                    throw new InvalidOperationException("房间地图已变更，请重新开始。");
            }
            if (session.IsHost)
            {
                // Rate limiting may hold START behind ordinary messages. Check again at the
                // actual write, before the first START commits both sides to this game.
                await irc.SendCheckedNoticeAsync(session.Room.ChannelName, start,
                    () => ValidateHostedLaunch(session, ct)).ConfigureAwait(false);
                if (v3) await irc.SendCtcpNoticeAsync(session.Room.ChannelName, "CY" + start, coalesceKey: "cystart:" + session.Room.ChannelName).ConfigureAwait(false);
            }
            CnCNetRoomSession afterStart;
            lock (gate)
            {
                if (active?.Room.ChannelName != session.Room.ChannelName) return;
                // The tunnel may have resolved after cancel, a second click or a room change.
                RequireMatchingEngine(session);
                if (active.IsHost != session.IsHost || (!session.IsHost &&
                    (launch.LocalReady == null || !ReferenceEquals(launch.LocalReady, active.LocalReady))))
                    throw new InvalidOperationException("本机准备状态已改变，请重新准备。");
                bridge?.Dispose();
                bridge = next;
                pendingMatch = config;
                next = null;
                active.Slots = session.Slots.Select(s => s.Copy()).ToArray();
                if (active.IsHost) active.HostReadyRevision++;
                active.LocalReady = null;
                foreach (var slot in active.Slots.Where(s => s.State == SlotState.Human)) slot.IsReady = false;
                afterStart = active.Snapshot();
            }
            MatchLaunchReady?.Invoke(ini, config, session.Room);
            if (!afterStart.IsHost) _ = ObserveAsync(SendReadyAsync(afterStart));
            RoomStateChanged?.Invoke(afterStart);
        }
        finally { next?.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed != 0) return;
        manualDisconnect = true;
        try
        {
            if (irc.IsConnected)
            {
                await LeaveActiveRoomAsync().ConfigureAwait(false);
                await irc.DisconnectAsync().ConfigureAwait(false);
            }
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        manualDisconnect = true;
        lifetime.Cancel();
        irc.Dispose();
        lock (gate) ResetRoom();
        lifetime.Dispose();
    }
}
