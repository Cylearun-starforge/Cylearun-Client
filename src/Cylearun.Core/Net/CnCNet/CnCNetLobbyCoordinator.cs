using System.Globalization;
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
    internal int RulesRevision { get; set; }
    internal int PreviousGame { get; set; }
    public GameMapInfo? VerifiedMap { get; internal set; }
    internal RoomReadyBlocker LocalBlocker { get; set; }
    internal RoomReadyBlocker ReportedBlocker { get; set; }
    internal string ReadySuffix => UsesFullOptions ? $" {RulesRevision} {PreviousGame} {(byte)LocalBlocker}" : "";

    internal bool TryReadStatus(string payload, out bool ready, out RoomReadyBlocker blocker)
    {
        var fields = payload.Split(' ');
        ready = fields[0] == "1";
        blocker = RoomReadyBlocker.None;
        if (!ready && fields[0] != "0") return false;
        if (!UsesFullOptions) return fields.Length == 1;
        if (fields.Length != 4 || fields[1] != RulesRevision.ToString() || fields[2] != PreviousGame.ToString() ||
            fields[3].Length != 1 || fields[3][0] is < '0' or > '4') return false;
        blocker = (RoomReadyBlocker)(fields[3][0] - '0');
        return !ready || blocker == RoomReadyBlocker.None;
    }
    internal bool IsLightCone => SupportsRoomVersion(Room.GameVersion, true);
    internal string StatePrefix => IsLightCone ? "LCMP " : "CYMP ";
    internal string OptionsPrefix => IsLightCone ? "LCOPT " : "CYOPT ";
    public bool UsesFullOptions => Room.GameVersion == RoomVersion(IsLightCone, true);
    public GameMatchOptions? MatchOptions { get; internal set; }
    public bool IsReady => LocalReady != null;
    internal PlayerSlot? PendingSeat { get; set; }
    public bool HasPendingSeat => PendingSeat != null;
    public CnCNetTunnelInfo? Tunnel { get; internal set; }
    public IReadOnlyList<PlayerSlot> Slots { get; internal set; } = Array.Empty<PlayerSlot>();

    internal void InvalidateReadiness()
    {
        HostReadyRevision++;
        if (UsesFullOptions) RulesRevision++;
        foreach (var slot in Slots.Where(s => s.State == SlotState.Human)) slot.IsReady = false;
    }

    internal CnCNetRoomSession Snapshot() => new()
    {
        Room = Room.Copy(), IsHost = IsHost, LocalReady = LocalReady, Tunnel = Tunnel?.Copy(),
        Slots = Slots.Select(s => s.Copy()).ToArray(), HostReadyRevision = HostReadyRevision,
        MatchOptions = MatchOptions?.Copy(), RulesRevision = RulesRevision, PreviousGame = PreviousGame,
        PendingSeat = PendingSeat?.Copy(), LocalBlocker = LocalBlocker, VerifiedMap = VerifiedMap
    };
}

public sealed class CnCNetLobbyCoordinator : IDisposable, IAsyncDisposable
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly MessagePackSerializerOptions CympOptions =
        MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray)
            .WithSecurity(MessagePackSecurity.UntrustedData.WithMaximumDecompressedSize(16 * 1024));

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
    private (string Directory, GameMapInfo[] Maps)? readinessCatalog;
    private long probeGeneration;
    private readonly Dictionary<string, uint> relayIds = new(IgnoreCase);
    private string? relayIdEndpoint;
    private V3TunnelConnection? relayConnection;
    private V3LocalTunnelBridge? bridge;
    private (NetworkMatchSessionConfig Config, GameMatchOptions? Options)? pendingMatch;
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
    private HostedMatch? hostedGame;
    public bool IsHostingMatch { get { lock (gate) return hostedGame != null; } }

    private sealed record HostedMatch(int Id, bool UnlockOnReturn)
    {
        public bool Finishing { get; set; }
    }

    public string ActiveLobbyChannel { get; private set; } = CylearunChannel;
    // Local game layout only. The room snapshot carries faction IDs, never engine indices.
    public bool IsLightCone { get; set; }
    public bool IncludeOfficialYrChannels { get; private set; }
    public string CurrentNick => irc.CurrentNick;
    public string? AuthenticatedAccount => irc.AuthenticatedAccount;
    public bool IsConnected => irc.IsConnected;
    public CnCNetRoomSession? ActiveRoom { get { lock (gate) return active?.Snapshot(); } }
    public IReadOnlyList<MultiplayerRoomInfo> Rooms { get { lock (gate) return rooms.Values.Select(r => r.Copy()).ToArray(); } }
    public IReadOnlyList<CnCNetTunnelInfo> Tunnels { get { lock (gate) return tunnels.Values.Select(t => t.Copy()).ToArray(); } }

    public event Action<bool, string>? ConnectionStateChanged;
    public event Action<string>? NicknameChanged;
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
            // A password is supplied for a single login. Only guest sessions can reconnect unattended.
            if (!irc.RequiresCredentials && !manualDisconnect && disposed == 0 && !string.IsNullOrEmpty(lastDisplayUsername))
                _ = TryAutoReconnectAsync();
        };
        irc.ChatMessageReceived += (channel, nick, text) => ChatLineAdded?.Invoke(channel, $"<{nick}> {text}");
        irc.ChannelUsersReceived += (channel, names) => UpdateUsers(channel, names);
        irc.UserJoined += (channel, nick) => UpdateUsers(channel, null, nick);
        irc.UserRenamed += RenameUser;
        irc.UserParted += Part;
        irc.UserKicked += (channel, nick, _) =>
        {
            bool removed = IgnoreCase.Equals(CurrentNick, nick) && IgnoreCase.Equals(ActiveRoom?.Room.ChannelName, channel);
            Part(channel, nick);
            if (removed) JoinError?.Invoke("你已被移出房间。");
        };
        irc.UserQuit += (nick, _) =>
        {
            HashSet<string> channels;
            bool changed = false;
            lock (gate)
            {
                channels = users.Where(p => p.Value.Contains(nick)).Select(p => p.Key).ToHashSet(IgnoreCase);
                // A room snapshot or a QUIT may arrive before the first NAMES response.
                if (active != null && IgnoreCase.Equals(nick, active.Room.HostName))
                    channels.Add(active.Room.ChannelName);
                foreach (var channel in rooms.Where(p => IgnoreCase.Equals(p.Value.HostName, nick)).Select(p => p.Key).ToArray())
                    changed |= rooms.Remove(channel);
            }
            foreach (string channel in channels) Part(channel, nick);
            if (changed) RoomsUpdated?.Invoke(Rooms);
        };
        irc.ChannelJoinFailed += (channel, code, reason) =>
        {
            if (IgnoreCase.Equals(ActiveRoom?.Room.ChannelName, channel)) ClearRoom(channel);
            JoinError?.Invoke($"{channel} ({code}) {reason}");
        };
        irc.CtcpReceived += (target, nick, message, isNotice) => { _ = ObserveAsync(ReceiveAsync(target, nick, message)); };
        _ = MaintainAsync(lifetime.Token);
    }

    private async Task ObserveAsync(Task task, CancellationToken ct = default)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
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

        var refresh = ObserveAsync(RefreshTunnelsAsync(cache, ct), ct);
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
            if (active != null)
            {
                active.Tunnel = tunnels.GetValueOrDefault(active.Room.TunnelAddress);
                ResolveTunnel(active.Room, tunnels);
            }
        }
        TunnelsUpdated?.Invoke(Tunnels);
        RoomsUpdated?.Invoke(Rooms);
        await ProbeGuestAsync().ConfigureAwait(false);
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
            if (active == null || pendingMatch is not { } queued || !ReferenceEquals(config, queued.Config))
                throw new InvalidOperationException("对局已变更，请重新准备。");
            RequireMatchingEngine(active);
            var result = bridge;
            bridge = null;
            pendingMatch = null;
            if (active.MatchOptions != queued.Options)
            {
                result?.Dispose();
                throw new InvalidOperationException("房间规则已变更，请重新准备。");
            }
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
        hostedGame = null;
        ReleasePendingMatch();
        relayIdEndpoint = null;
        relayIds.Clear();
        relayConnection?.Dispose();
        relayConnection = null;
    }

    private void ReleasePendingMatch()
    {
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

    private void RenameUser(string oldNick, string newNick)
    {
        bool Rename(MultiplayerRoomInfo room)
        {
            bool host = IgnoreCase.Equals(room.HostName, oldNick);
            if (!host && !room.PlayerNames.Contains(oldNick, IgnoreCase)) return false;
            if (host) room.HostName = newNick;
            room.PlayerNames = room.PlayerNames.Select(n => IgnoreCase.Equals(n, oldNick) ? newNick : n).ToArray();
            return true;
        }

        var changed = new List<(string Channel, string[] Users)>();
        CnCNetRoomSession? session = null;
        bool listings = false;
        lock (gate)
        {
            foreach (var (channel, members) in users)
            {
                if (!members.Remove(oldNick)) continue;
                members.Add(newNick);
                changed.Add((channel, members.OrderBy(n => n, IgnoreCase).ToArray()));
            }
            foreach (var room in rooms.Values) listings |= Rename(room);
            if (active != null)
            {
                var seat = active.Slots.FirstOrDefault(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, oldNick));
                if (Rename(active.Room) || seat != null)
                {
                    // WPF refuses a queued launch if its host no longer matches the room.
                    if (IgnoreCase.Equals(active.Room.HostName, newNick)) ReleasePendingMatch();
                    if (seat != null) seat.Username = newNick;
                    if (relayIds.Remove(oldNick, out var id)) relayIds[newNick] = id;
                    // Only the host advances the rules revision. Guests wait for its new roster.
                    if (active.IsHost) active.InvalidateReadiness();
                    else
                    {
                        foreach (var player in active.Slots) player.IsReady = false;
                    }
                    active.LocalReady = null;
                    active.PendingSeat = null;
                    pending = null;
                    session = active.Snapshot();
                }
            }
        }
        if (IgnoreCase.Equals(newNick, CurrentNick)) NicknameChanged?.Invoke(newNick);
        foreach (var (channel, names) in changed) UsersUpdated?.Invoke(channel, names);
        if (listings) RoomsUpdated?.Invoke(Rooms);
        if (session == null) return;
        RoomStateChanged?.Invoke(session);
        if (session.IsHost) _ = ObserveAsync(SendStateAsync(session));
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
        var session = ActiveRoom;
        if (session != null && IgnoreCase.Equals(channel, session.Room.ChannelName) && IgnoreCase.Equals(nick, session.Room.HostName))
        {
            bool changed;
            lock (gate) changed = rooms.Remove(channel);
            ClearRoom(channel);
            UsersUpdated?.Invoke(channel, Array.Empty<string>());
            if (changed) RoomsUpdated?.Invoke(Rooms);
            _ = ObserveAsync(irc.PartChannelAsync(channel));
            JoinError?.Invoke("房主已离开，房间已关闭。");
            return;
        }
        UpdateUsers(channel, null, nick, true);
    }

    private void UpdateUsers(string channel, IReadOnlyList<string>? names, string? nick = null, bool remove = false)
    {
        // Joining an expired listing creates an empty IRC channel owned by the guest.
        if (names != null && ActiveRoom is { IsHost: false } guest &&
            IgnoreCase.Equals(channel, guest.Room.ChannelName) && !names.Contains(guest.Room.HostName, IgnoreCase))
        {
            Part(channel, guest.Room.HostName);
            return;
        }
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
                    foreach (var departed in relayIds.Keys.Where(n => !set.Contains(n)).ToArray())
                        relayIds.Remove(departed);
                    active.HostReadyRevision++;
                    // A guest already in the first NAMES response may have no subsequent JOIN.
                    broadcastRoster = (active.IsLightCone || active.UsesFullOptions) && names != null;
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
                }
                NormalizeSeatsForMode(active, slots);
                if (active.IsHost && active.UsesFullOptions && !RoomLaunchReadiness.SameSeats(active.Slots, slots))
                    active.InvalidateReadiness();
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

    public Task CreateRoomAsync(string roomName, int maxPlayers, string? customPassword, CnCNetTunnelInfo? tunnel,
        string mapName, string mapSha1, string gameMode, CancellationToken ct = default) =>
        CreateRoomAsync(roomName, maxPlayers, customPassword, tunnel, mapName, mapSha1, gameMode, null, ct);

    public Task CreateRoomAsync(string roomName, int maxPlayers, string? customPassword, CnCNetTunnelInfo? tunnel,
        string mapName, string mapSha1, GameMatchOptions options, CancellationToken ct = default) =>
        CreateRoomAsync(roomName, maxPlayers, customPassword, tunnel, mapName, mapSha1, options.GameMode, options.Copy(), ct);

    private async Task CreateRoomAsync(string roomName, int maxPlayers, string? customPassword, CnCNetTunnelInfo? tunnel,
        string mapName, string mapSha1, string gameMode, GameMatchOptions? options, CancellationToken ct)
    {
        if (options != null) RoomRules.Validate(options, LocalMap?.GetMode(gameMode));
        if (options != null && LocalMap is { IsOfficial: false } selected)
            mapName = PublishedMapName(selected, mapName, gameMode);
        if (maxPlayers is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(maxPlayers));
        bool officialYr = ActiveLobbyChannel == YrChatChannel && IncludeOfficialYrChannels;
        string channel = GenerateGameChannelName(officialYr: officialYr);
        var room = new MultiplayerRoomInfo
        {
            RoomId = channel, ChannelName = channel, RoomName = roomName, HostName = CurrentNick,
            PlayerNames = new[] { CurrentNick }, MaxPlayers = maxPlayers, HasPassword = !string.IsNullOrWhiteSpace(customPassword),
            MapName = mapName, MapSha1 = mapSha1, GameMode = gameMode, GameVersion = RoomVersion(IsLightCone, options != null),
            IsOfficialYrChannel = officialYr, TunnelAddress = tunnel?.EndpointKey ?? "[DYN]",
            IsDynamicTunnel = tunnel == null, TunnelName = tunnel?.Name ?? "", PingMs = tunnel?.PingMs ?? -1
        };
        await EnterAsync(new() { Room = room, IsHost = true, Tunnel = tunnel?.Copy(), MatchOptions = options,
                RulesRevision = options == null ? 0 : 1 },
            customPassword, ct).ConfigureAwait(false);
    }

    public async Task JoinRoomAsync(MultiplayerRoomInfo room, string? customPassword = null, CancellationToken ct = default)
    {
        if (!SupportsRoomVersion(room.GameVersion, IsLightCone))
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
                    await irc.SendQueuedAsync($"TOPIC {channel} :{RevisionFor(room.GameVersion)};{DefaultGameId}", coalesceKey: "topic:" + channel, ct: ct).ConfigureAwait(false);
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

#if DEBUG || DEVELOPER
    public Func<IReadOnlyList<string>>? DiagnosticOverlays { get; set; }
#endif

    // Freeze the launcher's catalog on its owning thread. File verification runs on a worker.
    public Task RefreshReadinessMapsAsync(string directory, IEnumerable<GameMapInfo> maps)
    {
        var catalog = maps.ToArray();
        lock (gate) readinessCatalog = (directory, catalog);
        return ProbeGuestAsync();
    }

    private async Task ProbeGuestAsync()
    {
        CnCNetRoomSession owner, snapshot;
        (string Directory, GameMapInfo[] Maps) catalog;
        long generation;
        lock (gate)
        {
            if (active is not { IsHost: false, UsesFullOptions: true, MatchOptions: not null } ||
                readinessCatalog == null || !active.Slots.Any(s => s.IsLocalPlayer)) return;
            owner = active;
            snapshot = owner.Snapshot();
            catalog = readinessCatalog.Value;
            generation = ++probeGeneration;
        }
#if DEBUG || DEVELOPER
        var overlays = DiagnosticOverlays?.Invoke();
        var (map, blocker) = await Task.Run(() =>
            RoomReadinessProbe.Evaluate(snapshot, catalog.Directory, catalog.Maps, overlays)).ConfigureAwait(false);
#else
        var (map, blocker) = await Task.Run(() =>
            RoomReadinessProbe.Evaluate(snapshot, catalog.Directory, catalog.Maps)).ConfigureAwait(false);
#endif
        Task notify = Task.CompletedTask;
        lock (gate)
        {
            if (disposed != 0 || active != owner || generation != probeGeneration ||
                owner.RulesRevision != snapshot.RulesRevision || owner.PreviousGame != snapshot.PreviousGame) return;
            var local = owner.Slots.FirstOrDefault(s => s.IsLocalPlayer);
            if (local == null) return;
            bool report = owner.ReportedBlocker != blocker;
            if (!report && owner.LocalBlocker == blocker && owner.VerifiedMap == map) return;
            owner.VerifiedMap = map;
            owner.LocalBlocker = local.ReadyBlocker = blocker;
            if (blocker != RoomReadyBlocker.None)
            {
                owner.LocalReady = null;
                local.IsReady = false;
            }
            snapshot = owner.Snapshot();
            if (report)
            {
                owner.ReportedBlocker = blocker;
                notify = SendReadyAsync(snapshot);
            }
        }
        RoomStateChanged?.Invoke(snapshot);
        await notify.ConfigureAwait(false);
    }

    public Task ToggleReadyAsync()
    {
        var current = RequireRoom();
        return SetGuestReadyAsync(current.IsReady ? null : new RoomLaunchReadiness(current));
    }

    private Task SendReadyAsync(CnCNetRoomSession session)
    {
        // Legacy CY clients can enter an IRC channel without checking its advertised version.
        string command = session.IsLightCone ? "LCREADY " : "READY ";
        return irc.SendCtcpNoticeAsync(session.Room.ChannelName, command + (session.IsReady ? "1" : "0") + session.ReadySuffix,
            coalesceKey: "ready:" + session.Room.ChannelName);
    }

    public async Task SetGuestReadyAsync(RoomLaunchReadiness? ready)
    {
        bool needsProbeBeforeReady;
        lock (gate)
        {
            var pendingCheck = active ?? throw new InvalidOperationException("No room.");
            needsProbeBeforeReady = ready != null && pendingCheck.UsesFullOptions &&
                pendingCheck.VerifiedMap == null && readinessCatalog != null;
        }
        if (needsProbeBeforeReady)
            await ProbeGuestAsync().ConfigureAwait(false);

        CnCNetRoomSession session;
        Task notice;
        lock (gate)
        {
            var current = active ?? throw new InvalidOperationException("No room.");
            if (ready != null) RequireMatchingEngine(current);
            if (ready != null && current.UsesFullOptions && current.MatchOptions == null)
                throw new InvalidOperationException("正在等待房主同步对局规则。");
            if (ready != null && current.LocalBlocker != RoomReadyBlocker.None)
                throw new InvalidOperationException(RoomReadinessProbe.Guidance(current.LocalBlocker));
            if (ready != null && current.UsesFullOptions && current.MatchOptions != null)
                RoomRules.Validate(current.MatchOptions, (current.VerifiedMap ?? LocalMap)?.GetMode(current.MatchOptions.GameMode));
            if (ready != null && current.HasPendingSeat)
                throw new InvalidOperationException("请等待房主确认席位后再准备。");
            if (current.IsHost || (ready != null && !ready.Matches(current)))
                throw new InvalidOperationException("房间或地图已改变，请重新准备。");
            if (ready != null && current.UsesFullOptions &&
                (current.Tunnel == null || !IgnoreCase.Equals(current.Room.TunnelAddress, current.Tunnel.EndpointKey)))
                throw new InvalidOperationException("本机未找到房间中继，请刷新列表或让房主重新选择中继。");
            current.LocalReady = ready;
            foreach (var slot in current.Slots.Where(x => x.IsLocalPlayer)) slot.IsReady = current.IsReady;
            session = current.Snapshot();
            notice = SendReadyAsync(session);
        }
        RoomStateChanged?.Invoke(session);
        try { await notice.ConfigureAwait(false); }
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

    public async Task RequestPlayerOptionsAsync(PlayerSlot slot)
    {
        CnCNetRoomSession session;
        PlayerSlot requested;
        string wireFaction;
        lock (gate)
        {
            session = RequireRoom();
            RequireMatchingEngine(session);
            if (session.HasPendingSeat) throw new InvalidOperationException("请等待房主确认上一次席位选择。");
            if (session.IsHost || session.IsReady || session.MatchOptions == null || slot.State != SlotState.Human ||
                !IgnoreCase.Equals(CurrentNick, slot.Username) ||
                !TryApplyPlayerOptions(session, CurrentNick, slot.FactionId, slot.ColorIndex, slot.SpawnLocation, (int)slot.Team))
                throw new InvalidOperationException("请取消准备并选择本机可用的阵营、颜色、出生点和队伍。");
            requested = session.Slots.Single(s => s.IsLocalPlayer);
            wireFaction = requested.FactionId;
            if (Encoding.UTF8.GetByteCount(wireFaction) > 32 &&
                ResolveCatalogAndMode(session).Catalog.TryEncodeOrdinal(wireFaction, out int ord))
            {
                wireFaction = $"@ord:{ord}";
            }
            var candidate = $"{session.RulesRevision} {wireFaction} {requested.ColorIndex} {requested.SpawnLocation} {(int)requested.Team}";
            if (!CnCNetIrcClient.FitsRoomNotice(session.Room.ChannelName, session.OptionsPrefix + candidate))
                throw new InvalidOperationException("席位请求超过 IRC 单行限制，请更换阵营后重试。");
            active!.PendingSeat = requested;
        }
        RoomStateChanged?.Invoke(ActiveRoom);
        try
        {
            var request = $"{session.RulesRevision} {wireFaction} {requested.ColorIndex} {requested.SpawnLocation} {(int)requested.Team}";
            await irc.SendCtcpNoticeAsync(session.Room.ChannelName, session.OptionsPrefix + request,
                coalesceKey: "options:" + session.Room.ChannelName).ConfigureAwait(false);
            _ = ExpireSeatRequestAsync(requested, lifetime.Token);
        }
        catch
        {
            lock (gate) { if (active?.PendingSeat == requested) active.PendingSeat = null; }
            RoomStateChanged?.Invoke(ActiveRoom);
            throw;
        }
    }

    private async Task ExpireSeatRequestAsync(PlayerSlot requested, CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        lock (gate)
        {
            if (active?.PendingSeat != requested) return;
            active.PendingSeat = null;
        }
        RoomStateChanged?.Invoke(ActiveRoom);
        JoinError?.Invoke("房主未确认席位，请核对当前席位后重试。");
    }

    // A UI selection is a local immutable catalog snapshot. It is never serialized into R2.
    private volatile GameMapInfo? localMap;
    public GameMapInfo? LocalMap { get => localMap; set => localMap = value; }

    private (GameOptionsCatalog Catalog, GameModeDefinition? Mode) ResolveCatalogAndMode(CnCNetRoomSession session, string? gameModeOverride = null)
    {
        var map = session.VerifiedMap ?? LocalMap;
        GameOptionsCatalog catalog;
        if (map?.GameOptions != null)
        {
            catalog = map.GameOptions;
        }
        else if (readinessCatalog is { } rc)
        {
            catalog = rc.Maps.FirstOrDefault(m => m.IsLightCone == session.IsLightCone)?.GameOptions
                ?? FactionCatalog.Load(rc.Directory, session.IsLightCone);
        }
        else
        {
            catalog = FactionCatalog.Load((Ini.IniDocument?)null, session.IsLightCone);
        }
        return (catalog, map?.GetMode(gameModeOverride ?? session.Room.GameMode));
    }

    private static int[] AllowedColorIndices(GameOptionsCatalog catalog, GameModeDefinition? mode) =>
        catalog.GetAllowedColorIndices(mode);

    private void NormalizeSeatsForMode(CnCNetRoomSession session, IList<PlayerSlot> slots, string? gameModeOverride = null)
    {
        if (!session.UsesFullOptions && !session.IsLightCone) return;
        var (catalog, mode) = ResolveCatalogAndMode(session, gameModeOverride);
        var allowedColors = session.UsesFullOptions
            ? AllowedColorIndices(catalog, mode)
            : Enumerable.Range(0, YrColorPalette.Colors.Count).ToArray();
        var bannedHuman = mode?.DisallowedHumanPlayerSides.Where(i => i >= 0 && i < catalog.Sides.Count).ToHashSet() ?? new HashSet<int>();
        var bannedBot = mode?.DisallowedComputerPlayerSides.Where(i => i >= 0 && i < catalog.Sides.Count).ToHashSet() ?? new HashSet<int>();

        foreach (var slot in slots)
        {
            if (slot.State == SlotState.Empty) continue;
            if (session.UsesFullOptions && (mode?.ForceNoTeams == true || mode?.IsCoop == true))
                slot.Team = PlayerTeam.None;

            if (session.UsesFullOptions && mode != null)
            {
                var banned = slot.State == SlotState.Human ? bannedHuman : bannedBot;
                bool allowObs = slot.State == SlotState.Human && !mode.IsCoop;
                if (catalog.TryResolveChoice(slot.FactionId, banned, allowObs, requireMultipleForRandom: true, out var resolved))
                {
                    slot.FactionId = resolved!.Id;
                }
                else
                {
                    var allowedSides = catalog.Sides.Where(s => !banned.Contains(s.CatalogIndex)).ToArray();
                    if (allowedSides.Length == 1) slot.FactionId = allowedSides[0].Id;
                    else if (allowedSides.Length > 1) slot.FactionId = "random";
                }
            }

            bool needsColor = (session.IsLightCone && slot.ColorIndex == -1) ||
                              (session.UsesFullOptions && slot.ColorIndex >= 0 && !allowedColors.Contains(slot.ColorIndex));
            if (needsColor && allowedColors.Length > 0)
            {
                slot.ColorIndex = allowedColors.FirstOrDefault(
                    c => !slots.Any(s => s != slot && s.State != SlotState.Empty && s.ColorIndex == c),
                    allowedColors[0]);
            }
        }
    }

    private bool TryApplyPlayerOptions(CnCNetRoomSession session, string nick, string faction,
        int color, int start, int team)
    {
        var target = session.Slots.FirstOrDefault(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, nick));
        if (target == null || target.IsReady || IgnoreCase.Equals(nick, session.Room.HostName)) return false;
        if (string.IsNullOrWhiteSpace(faction) || faction.Any(char.IsControl)) return false;

        var (catalog, mode) = ResolveCatalogAndMode(session);
        if (session.UsesFullOptions && faction.StartsWith("@ord:", StringComparison.Ordinal))
        {
            if (!int.TryParse(faction.AsSpan(5), out int ord)) return false;
            faction = catalog.DecodeOrdinal(ord);
            if (faction == "random") return false;
        }

        string normalizedFaction;
        if (!session.UsesFullOptions)
        {
            if (faction.Equals("observer", StringComparison.OrdinalIgnoreCase))
            {
                normalizedFaction = "observer";
                start = 0;
            }
            else if (faction.Equals("random", StringComparison.OrdinalIgnoreCase))
            {
                normalizedFaction = "random";
            }
            else
            {
                var legacySides = session.IsLightCone ? FactionCatalog.BygoneFactions : FactionCatalog.AllPlayable;
                var legacy = legacySides.FirstOrDefault(f => f.Id.Equals(faction, StringComparison.OrdinalIgnoreCase));
                if (legacy == null) return false;
                normalizedFaction = legacy.Id;
            }
        }
        else
        {
            var bannedHumanSides = mode?.DisallowedHumanPlayerSides
                .Where(i => i >= 0 && i < catalog.Sides.Count).ToHashSet() ?? new HashSet<int>();
            if (!catalog.TryResolveChoice(faction, bannedHumanSides, allowObserver: mode?.IsCoop != true,
                    requireMultipleForRandom: mode != null, out var resolved))
                return false;
            normalizedFaction = resolved!.Id;
            if (normalizedFaction == "observer") start = 0;
        }

        var allowedColors = session.UsesFullOptions
            ? AllowedColorIndices(catalog, mode)
            : Enumerable.Range(0, YrColorPalette.Colors.Count).ToArray();
        if (allowedColors.Length == 0 ||
            (color != -1 && !allowedColors.Contains(color)) ||
            start is < 0 or > SpawnIniBuilder.MaxPlayers ||
            team is < 0 or > (int)PlayerTeam.D ||
            (team != 0 && (mode?.ForceNoTeams == true || mode?.IsCoop == true)) ||
            session.Slots.Any(s => s != target && s.State != SlotState.Empty &&
                ((color >= 0 && color == s.ColorIndex) || (start > 0 && start == s.SpawnLocation))))
            return false;

        if (session.IsHost && session.UsesFullOptions)
        {
            var preview = session.Slots.Select(s => s.Copy()).ToArray();
            var previewTarget = preview.First(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, nick));
            previewTarget.FactionId = normalizedFaction;
            previewTarget.ColorIndex = color;
            previewTarget.SpawnLocation = start;
            previewTarget.Team = (PlayerTeam)team;
            try
            {
                BuildEncodedState(session, preview, session.Room.MapName, session.Room.MapSha1,
                    session.Room.GameMode, session.MatchOptions, launch: null, catalog);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        target.FactionId = normalizedFaction;
        target.ColorIndex = color;
        target.SpawnLocation = start;
        target.Team = (PlayerTeam)team;
        return true;
    }

    public Task KickPlayerAsync(string nickname)
    {
        var channel = RequireRoom(true).Room.ChannelName;
        void CheckGuest()
        {
            lock (gate)
            {
                if (active is not { IsHost: true } || active.Room.ChannelName != channel ||
                    string.IsNullOrWhiteSpace(nickname) || nickname.Any(c => char.IsWhiteSpace(c) || c is ',' or ':') ||
                    IgnoreCase.Equals(nickname, CurrentNick) || !users.TryGetValue(channel, out var present) ||
                    !present.Contains(nickname))
                    throw new InvalidOperationException("请先选择房间内的其他玩家。");
            }
        }
        CheckGuest();
        // Only the server's KICK echo changes the roster. The queue can outlive membership.
        return irc.KickAsync(channel, nickname, CheckGuest);
    }

    public async Task ToggleLockAsync()
    {
        var session = RequireRoom(true);
        lock (gate) RequireEditableRoom();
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
            RequireEditableRoom();
            if (active.UsesFullOptions && (active.Tunnel?.Version != tunnel.Version ||
                !IgnoreCase.Equals(active.Room.TunnelAddress, tunnel.EndpointKey)))
                active.InvalidateReadiness();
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
        string? mapSha1 = null) => BroadcastRoomStateAsync(slots, mapName, gameMode, null, mapSha1);

    public Task BroadcastRoomStateAsync(IReadOnlyList<PlayerSlot> slots, string mapName, GameMatchOptions options,
        string? mapSha1 = null) => BroadcastRoomStateAsync(slots, mapName, options.GameMode, options.Copy(), mapSha1);

    private static string PublishedMapName(GameMapInfo selected, string mapName, string gameMode)
    {
        string published = RoomMapFile.PublicNameOf(selected);
        if ((mapName != selected.DisplayName && mapName != published) || !selected.SupportsMode(gameMode))
            throw new InvalidOperationException("所选地图与房间地图或模式不一致，请重新选择。");
        return published;
    }

    private Task BroadcastRoomStateAsync(IReadOnlyList<PlayerSlot> slots, string mapName, string gameMode,
        GameMatchOptions? options, string? mapSha1)
    {
        if (options != null) RoomRules.Validate(options, LocalMap?.GetMode(gameMode));
        if (options != null && LocalMap is { } selected)
            mapName = PublishedMapName(selected, mapName, gameMode);
        if (slots.Count > 8) throw new ArgumentOutOfRangeException(nameof(slots));
        CnCNetRoomSession session;
        lock (gate)
        {
            if (active is not { IsHost: true }) throw new InvalidOperationException("Host required.");
            RequireEditableRoom();
            if (active.UsesFullOptions != (options != null))
                throw new InvalidOperationException("房间协议与规则版本不一致。");
            if (users.TryGetValue(active.Room.ChannelName, out var present) &&
                !present.SetEquals(slots.Where(s => s.State == SlotState.Human).Select(s => s.Username)))
                throw new InvalidOperationException("房间成员已变更，请核对席位后重新设置。");
            var nextSha1 = mapSha1 ?? (mapName == active.Room.MapName ? active.Room.MapSha1 : "");
            var edited = slots.Select(s => s.Copy()).ToArray();
            NormalizeSeatsForMode(active, edited, gameMode);
            var sameRules = active.Room.MapName == mapName && IgnoreCase.Equals(active.Room.MapSha1, nextSha1) &&
                active.Room.GameMode == gameMode && active.MatchOptions == options &&
                (!active.UsesFullOptions || RoomLaunchReadiness.SameSeats(active.Slots, edited));
            // UI edits may have been queued before the most recent READY notice.
            foreach (var seat in edited)
            {
                var previous = seat.State == SlotState.Human ? active.Slots.FirstOrDefault(s =>
                    s.State == SlotState.Human && IgnoreCase.Equals(s.Username, seat.Username)) : null;
                seat.ReadyBlocker = previous?.ReadyBlocker ?? RoomReadyBlocker.None;
                if (seat.State == SlotState.Human) seat.IsReady = sameRules && previous?.IsReady == true;
            }
            BuildEncodedState(active, edited, mapName, nextSha1, gameMode, options, launch: null,
                ResolveCatalogAndMode(active, gameMode).Catalog);
            if (!sameRules) active.InvalidateReadiness();
            active.Slots = edited;
            active.Room.MapSha1 = nextSha1;
            active.Room.MapName = mapName;
            active.Room.GameMode = gameMode;
            active.MatchOptions = options;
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
        [Key(11)] public RoomReadyBlocker Blocker { get; set; }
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
        [Key(7)] public RoomRules? Rules { get; set; }
        [Key(8)] public int Revision { get; set; }
        [Key(9)] public int LaunchId { get; set; }
        [Key(10)] public int Seed { get; set; }
        [Key(11)] public PackedRoster? Packed { get; set; }
        [Key(12)] public int PreviousGame { get; set; }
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

    private static string BuildEncodedState(CnCNetRoomSession session, IReadOnlyList<PlayerSlot> slots,
        string mapName, string mapSha1, string gameMode, GameMatchOptions? options, LaunchData? launch,
        GameOptionsCatalog catalog)
    {
        var state = new CympState
        {
            Map = mapName,
            // Append the 20 raw bytes to keep CYMP within a single IRC notice.
            MapSha1 = mapSha1 is { Length: 40 } && mapSha1.All(Uri.IsHexDigit)
                ? Convert.FromHexString(mapSha1) : null,
            Mode = gameMode,
            Rules = options == null ? null : RoomRules.From(options),
            Revision = session.RulesRevision,
            PreviousGame = session.PreviousGame,
            Tunnel = session.Room.TunnelAddress,
            Locked = session.Room.IsLocked,
            Slots = slots.Select(s => new CympSeat
            {
                S = (int)s.State, N = s.Username, F = s.FactionId, C = s.ColorIndex, P = s.SpawnLocation,
                T = (int)s.Team, D = (int)s.Difficulty, B = s.BotStyle, R = s.IsReady, Clan = s.Clan, Title = s.Title,
                // Launch has already checked the live roster. UI seat copies can predate recovery.
                Blocker = launch == null ? s.ReadyBlocker : RoomReadyBlocker.None
            }).ToArray(),
            // R2 uses the same rules for the entire match. Only the id and seed are added at launch.
            LaunchId = session.UsesFullOptions ? launch?.Id ?? 0 : 0,
            Seed = session.UsesFullOptions ? launch?.Seed ?? 0 : 0,
            Launch = launch == null || session.UsesFullOptions ? null : new CympLaunchData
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

        string Encode() => Convert.ToBase64String(MessagePackSerializer.Serialize(state, CympOptions));
        var b64 = Encode();
        // Keep space for the server-added sender prefix. A full roster can otherwise
        // overflow one IRC line even after LZ4. Drop only cosmetic data in that case.
        if (session.UsesFullOptions && (b64.Length > 400 ||
            !CnCNetIrcClient.FitsRoomNotice(session.Room.ChannelName, session.StatePrefix + b64)))
        {
            state.Packed = PackedRoster.Pack(state.Slots, catalog);
            state.Slots = Array.Empty<CympSeat>();
            b64 = Encode();
        }
        if (session.UsesFullOptions &&
            !CnCNetIrcClient.FitsRoomNotice(session.Room.ChannelName, session.StatePrefix + b64))
        {
            throw new InvalidOperationException("房间席位同步消息超过 IRC 单行限制，请缩短昵称或自定义配置。");
        }
        return b64;
    }

    private Task WriteStateAsync(CnCNetRoomSession session, LaunchData? launch, CancellationToken ct)
    {
        var room = session.Room;
        var b64 = BuildEncodedState(session, session.Slots, room.MapName, room.MapSha1, room.GameMode,
            session.MatchOptions, launch, ResolveCatalogAndMode(session).Catalog);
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
        Task? cancelReadyNotice = null;
        bool probeGuest = false;
        bool syncSeats = false;
        bool rejectedSeat = false;
        lock (gate)
        {
            if (active == null || !IgnoreCase.Equals(channel, active.Room.ChannelName)) return;
            var readyPrefix = active.IsLightCone ? "LCREADY " : "READY ";
            if (active.IsHost && active.UsesFullOptions && message.StartsWith(active.OptionsPrefix, StringComparison.Ordinal))
            {
                // The IRC sender owns the seat. The payload cannot name another target or grant readiness.
                var fields = message[active.OptionsPrefix.Length..].Split(' ');
                if (fields.Length < 5 || !int.TryParse(fields[0], out var requested) || requested != active.RulesRevision ||
                    !int.TryParse(fields[^3], out int color) || !int.TryParse(fields[^2], out int start) ||
                    !int.TryParse(fields[^1], out int team) ||
                    !TryApplyPlayerOptions(active, nick, string.Join(' ', fields[1..^3]), color, start, team))
                    return;
                active.InvalidateReadiness();
                syncSeats = true;
            }
            else if (message.StartsWith(readyPrefix, StringComparison.Ordinal))
            {
                if (!active.TryReadStatus(message[readyPrefix.Length..], out var ready, out var blocker) ||
                    IgnoreCase.Equals(nick, active.Room.HostName) || IgnoreCase.Equals(nick, CurrentNick)) return;
                var seat = active.Slots.FirstOrDefault(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, nick));
                if (seat == null || (seat.IsReady == ready && seat.ReadyBlocker == blocker)) return;
                if (active.IsHost) active.HostReadyRevision++;
                syncSeats = active.IsHost && seat.ReadyBlocker != blocker;
                seat.IsReady = ready;
                seat.ReadyBlocker = blocker;
            }
            else
            {
                if (active.IsHost || !IgnoreCase.Equals(nick, active.Room.HostName)) return;
                if (message.StartsWith(active.StatePrefix, StringComparison.Ordinal))
                {
                    var bytes = Convert.FromBase64String(message[active.StatePrefix.Length..]);
                    var state = MessagePackSerializer.Deserialize<CympState>(bytes, CympOptions);
                    if (state == null || state.Slots.Length > 8 || active.UsesFullOptions != (state.Rules != null)) return;
                    if (active.UsesFullOptions && (state.Revision <= 0 || state.Revision < active.RulesRevision)) return;
                    if (active.UsesFullOptions ? state.Launch != null : state.LaunchId != 0) return;
                    if (state.Packed != null)
                    {
                        if (!active.UsesFullOptions || state.Slots.Length != 0) return;
                        state.Slots = state.Packed.Unpack(ResolveCatalogAndMode(active, state.Mode).Catalog);
                    }
                    if (state.Slots.Any(s => s.Blocker != RoomReadyBlocker.None &&
                        (!active.UsesFullOptions || s.Blocker > RoomReadyBlocker.TunnelUnavailable || s.R ||
                         s.S != (int)SlotState.Human || IgnoreCase.Equals(nick, s.N)))) return;
                    var options = state.Rules?.ToMatchOptions(state.Mode);
                    if (options != null)
                    {
                        var preResolvedMode = LocalMap != null && readinessCatalog == null
                            ? LocalMap.GetMode(state.Mode)
                            : null;
                        RoomRules.Validate(options, preResolvedMode, allowPendingDirectLock: readinessCatalog != null);
                    }
                    var launchId = state.Launch?.Id ?? state.LaunchId;
                    // A later full snapshot supersedes the old launch, even for a
                    // same-name map. A replay cannot make the old launch pending again.
                    if (launchId != 0 && !seenLaunchIds.Add(launchId)) return;
                    pending = null;
                    var slots = state.Slots.Select(s => new PlayerSlot
                    {
                        State = (SlotState)s.S, Username = s.N, FactionId = s.F, ColorIndex = s.C, SpawnLocation = s.P,
                        Team = (PlayerTeam)s.T, Difficulty = (BotDifficulty)s.D, BotStyle = s.B, IsReady = s.R,
                        Clan = s.Clan, Title = s.Title, ReadyBlocker = s.Blocker,
                        IsHost = (SlotState)s.S == SlotState.Human && IgnoreCase.Equals(nick, s.N),
                        IsLocalPlayer = (SlotState)s.S == SlotState.Human && IgnoreCase.Equals(CurrentNick, s.N)
                    }).ToArray();
                    var mapSha1 = state.MapSha1 is { Length: 20 }
                        ? Convert.ToHexString(state.MapSha1).ToLowerInvariant() : "";
                    probeGuest = active.UsesFullOptions && launchId == 0 &&
                        (active.RulesRevision != state.Revision || active.MatchOptions != options ||
                         active.Room.MapName != state.Map || active.Room.MapSha1 != mapSha1 ||
                         active.Room.TunnelAddress != state.Tunnel || !active.Slots.Any(s => s.IsLocalPlayer));
                    if (probeGuest && (active.Room.MapName != state.Map || active.Room.MapSha1 != mapSha1 ||
                        active.Room.GameMode != state.Mode)) active.VerifiedMap = null;
                    active.Slots = slots;
                    active.Room.MapName = state.Map;
                    active.Room.MapSha1 = mapSha1;
                    active.Room.GameMode = state.Mode;
                    active.MatchOptions = options;
                    // A newer revision either applied the request or superseded it.
                    if (state.Revision > active.RulesRevision && active.PendingSeat is { } pendingSeat)
                    {
                        rejectedSeat = !RoomLaunchReadiness.SameSeats(new[] { pendingSeat }, slots.Where(s => s.IsLocalPlayer));
                        active.PendingSeat = null;
                    }
                    active.RulesRevision = state.Revision;
                    active.PreviousGame = state.PreviousGame;
                    active.Room.IsLocked = state.Locked;
                    active.Room.TunnelAddress = state.Tunnel;
                    active.Room.IsDynamicTunnel = state.Tunnel == "[DYN]";
                    active.Tunnel = tunnels.GetValueOrDefault(state.Tunnel);
                    ResolveTunnel(active.Room, tunnels);
                    // The host can revoke but never grant local readiness. A → B → A may
                    // have been coalesced into a single snapshot for the original map.
                    bool cancelReady = active.LocalReady != null && (!active.LocalReady.Matches(active) ||
                        ((launchId == 0 || active.UsesFullOptions) && !slots.Any(s => s.IsLocalPlayer && s.IsReady)));
                    if (cancelReady)
                    {
                        active.LocalReady = null;
                        cancelReadyNotice = SendReadyAsync(active);
                    }
                    foreach (var s in slots.Where(s => s.IsLocalPlayer))
                    {
                        s.IsReady = active.IsReady;
                        // A host edit may have overtaken a report for the previous revision.
                        if (probeGuest) active.ReportedBlocker = s.ReadyBlocker;
                        if (readinessCatalog != null) s.ReadyBlocker = active.LocalBlocker;
                    }
                    if (state.LaunchId > 0 && active.MatchOptions != null)
                    {
                        pending = new LaunchData(state.LaunchId, state.Seed, active.MatchOptions.Copy(),
                            state.Map, active.LocalReady);
                    }
                    else if (state.Launch != null)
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
                    if ((active.UsesFullOptions || active.IsLightCone || !active.Room.IsOfficialYrChannel) && pending?.Id != id)
                        throw new InvalidDataException("缺少匹配的开局快照，请等待房主重新开始。");
                    if (pending != null && pending.Id != id) return;
                    launch = pending ?? new LaunchData(id, id, new GameMatchOptions { GameMode = active.Room.GameMode },
                        active.Room.MapName, active.LocalReady);
                    pending = null;
                    lastGame = id;
                    // The host committed this round even if local preparation subsequently fails.
                    if (active.UsesFullOptions) active.PreviousGame = id;
                }
                else return;
            }
            session = active.Snapshot();
        }
        if (rejectedSeat) JoinError?.Invoke("席位选择未生效，已恢复房主确认的设置。");
        RoomStateChanged?.Invoke(session);
        if (syncSeats) await SendStateAsync(session).ConfigureAwait(false);
        if (probeGuest) _ = ObserveAsync(ProbeGuestAsync());
        if (cancelReadyNotice != null) await cancelReadyNotice.ConfigureAwait(false);
        if (launch == null) return;
        try
        {
            if (launch.LocalReady == null || !ReferenceEquals(launch.LocalReady, session.LocalReady))
                throw new InvalidOperationException("这次开局未在本机准备，请等待房主重新开始。");
            await PrepareAsync(session, launch, message, lifetime.Token).ConfigureAwait(false);
        }
        catch when (session.UsesFullOptions)
        {
            CnCNetRoomSession? failed = null;
            lock (gate)
            {
                if (active?.Room.ChannelName == channel && active.PreviousGame == launch.Id &&
                    ReferenceEquals(active.LocalReady, session.LocalReady))
                {
                    active.LocalReady = null;
                    foreach (var seat in active.Slots.Where(s => s.State == SlotState.Human)) seat.IsReady = false;
                    failed = active.Snapshot();
                }
            }
            if (failed != null) RoomStateChanged?.Invoke(failed);
            throw;
        }
    }

    private void RequireEditableRoom()
    {
        if (hostedGame != null) throw new InvalidOperationException("对局正在进行，请在返回房间后修改设置。");
    }

    private async Task LockForHostedMatchAsync(CnCNetRoomSession session, int gameId, CancellationToken ct)
    {
        bool shouldLock;
        lock (gate)
        {
            ValidateHostedLaunch(session, ct);
            RequireEditableRoom();
            shouldLock = !active!.Room.IsLocked;
            hostedGame = new HostedMatch(gameId, shouldLock);
            active.Room.IsLocked = session.Room.IsLocked = true;
        }
        RoomStateChanged?.Invoke(ActiveRoom);
        if (shouldLock)
            await irc.SendQueuedAsync($"MODE {session.Room.ChannelName} +i").ConfigureAwait(false);
        ValidateHostedLaunch(session, ct);
        ScheduleInitialAdvertise(session.Room);
    }

    public async Task FinishHostedMatchAsync(int gameId)
    {
        string channel;
        HostedMatch game;
        lock (gate)
        {
            if (hostedGame?.Id != gameId || hostedGame.Finishing || active is not { IsHost: true }) return;
            channel = active.Room.ChannelName;
            game = hostedGame;
            game.Finishing = true;
            if (pendingMatch?.Config.GameId == gameId) ReleasePendingMatch();
        }
        try
        {
            if (game.UnlockOnReturn) await irc.SendQueuedAsync($"MODE {channel} -i").ConfigureAwait(false);
        }
        catch
        {
            lock (gate) { if (ReferenceEquals(hostedGame, game)) hostedGame = null; }
            RoomStateChanged?.Invoke(ActiveRoom);
            throw;
        }
        CnCNetRoomSession session;
        lock (gate)
        {
            if (active?.Room.ChannelName != channel || !ReferenceEquals(hostedGame, game)) return;
            hostedGame = null;
            if (game.UnlockOnReturn) active.Room.IsLocked = false;
            session = active.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        await SendStateAsync(session).ConfigureAwait(false);
    }

    private void ValidateHostedLaunch(CnCNetRoomSession launch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            RequireMatchingEngine(launch);
            if (disposed != 0 || active is not { IsHost: true } || active.Room.ChannelName != launch.Room.ChannelName ||
                active.HostReadyRevision != launch.HostReadyRevision || active.Room.MapName != launch.Room.MapName ||
                (active.UsesFullOptions && !RoomLaunchReadiness.SameSeats(active.Slots, launch.Slots)) ||
                !IgnoreCase.Equals(active.Room.MapSha1, launch.Room.MapSha1))
                throw new InvalidOperationException("房间或玩家准备状态已变更，请重新开始。");
            var names = launch.Slots.Where(s => s.State == SlotState.Human).Select(s => s.Username).ToHashSet(IgnoreCase);
            if (!names.SetEquals(active.Room.PlayerNames) ||
                !names.SetEquals(active.Slots.Where(s => s.State == SlotState.Human).Select(s => s.Username)))
                throw new InvalidOperationException("房间成员已变更，请确认后重新开始。");
            RoomLaunchReadiness.RequireGuests(CurrentNick, active.Slots);
            if (active.UsesFullOptions && (active.Tunnel == null || launch.Tunnel == null ||
                active.Tunnel.Version != launch.Tunnel.Version || !IgnoreCase.Equals(active.Tunnel.EndpointKey, launch.Tunnel.EndpointKey)))
                throw new InvalidOperationException("房间中继已失效，请刷新中继列表或更换中继后重新开始。");
        }
    }

    public async Task LaunchHostedMatchAsync(IReadOnlyList<PlayerSlot> slots, GameMatchOptions options, GameMapInfo? map,
        int? randomSeed = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var session = RequireRoom(true);
        if (session.UsesFullOptions && (options != session.MatchOptions || map == null || RoomMapFile.PublicNameOf(map) != session.Room.MapName))
            throw new InvalidOperationException("地图或对局规则与房间快照不一致，请重新同步后开始。");
        if (slots.Count > 8) throw new ArgumentOutOfRangeException(nameof(slots));
        session.Slots = slots.Select(s => s.Copy()).ToArray();
        var humans = session.Slots.Where(s => s.State == SlotState.Human).ToArray();
        var names = humans.Select(s => s.DisplayName).ToArray();
        if (!names.Contains(CurrentNick, IgnoreCase) || names.Distinct(IgnoreCase).Count() != names.Length ||
            names.Length > session.Room.MaxPlayers || names.Any(n => n.Any(c => char.IsControl(c) || c == ';')))
            throw new InvalidOperationException("Use unique IRC nicknames for all human players.");
        ValidateHostedLaunch(session, ct);
        var tunnel = session.Tunnel ?? Tunnels.FirstOrDefault(t => t.Version == 3 && t.PingMs > 0)
            ?? throw new InvalidOperationException("No reachable V3 tunnel.");
        foreach (var human in humans) human.IsReady = !IgnoreCase.Equals(human.Username, CurrentNick);
        session.Tunnel = tunnel;
        session.Room.TunnelAddress = tunnel.EndpointKey;
        session.Room.IsDynamicTunnel = false;
        // CYMP and the host's spawn.ini must use the same options across the network awaits.
        var launch = new LaunchData(Random.Shared.Next(1, int.MaxValue), randomSeed ?? Random.Shared.Next(),
            options.Copy(), session.UsesFullOptions ? session.Room.MapName : map?.DisplayName ?? "");
        string start;
        if (tunnel.Version == 3)
        {
            lock (gate)
            {
                ValidateHostedLaunch(session, ct);
                // Merely browsing other relays must not consume another set of mappings.
                if (!IgnoreCase.Equals(relayIdEndpoint, tunnel.EndpointKey))
                {
                    relayIds.Clear();
                    relayIdEndpoint = tunnel.EndpointKey;
                }
                // A mapping belongs to one continuous room membership, never to a global nickname.
                foreach (var name in names)
                {
                    if (relayIds.ContainsKey(name)) continue;
                    uint id;
                    do { id = (uint)Random.Shared.NextInt64(1, 1L << 32); } while (relayIds.ContainsValue(id));
                    relayIds.Add(name, id);
                }
                start = "STARTV3 " + launch.Id + string.Concat(names.Select(n => $";{relayIds[n]};{n};{tunnel.EndpointKey}"));
            }
        }
        else
        {
            var ports = await service.RequestV2PortsAsync(tunnel, humans.Length, ct).ConfigureAwait(false);
            start = "STARTV2 " + launch.Id + string.Concat(names.Select((n, i) => $";{n};{tunnel.Address}:{ports[i]}"));
        }
        var longest = tunnel.Version == 3 && !session.UsesFullOptions ? "CY" + start : start;
        if (!CnCNetIrcClient.FitsRoomNotice(session.Room.ChannelName, longest))
            throw new InvalidOperationException("开局消息超过 IRC 单行限制，请改用 IPv4 地址或较短的中继域名和昵称。");
        await stateWriter.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (session.UsesFullOptions)
                await LockForHostedMatchAsync(session, launch.Id, ct).ConfigureAwait(false);
            await WriteStateAsync(session, launch, ct).ConfigureAwait(false);
            await PrepareAsync(session, launch, start, ct).ConfigureAwait(false);
        }
        catch
        {
            if (session.UsesFullOptions) await ObserveAsync(FinishHostedMatchAsync(launch.Id)).ConfigureAwait(false);
            throw;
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
        var v2Ports = new HashSet<int>();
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
                    !int.TryParse(pair[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int rawPort) ||
                    !CnCNetTunnelService.TryNormalizeV2Port(rawPort, out int port) || !v2Ports.Add(port))
                    throw new InvalidDataException("Invalid V2 port.");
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
                var endpoint = new IPEndPoint(ip, tunnel.Port);
                lock (gate)
                {
                    if (active?.Room.ChannelName != session.Room.ChannelName || disposed != 0) return;
                    if (session.IsHost) ValidateHostedLaunch(session, ct);
                    else if (launch.LocalReady == null || !ReferenceEquals(launch.LocalReady, active.LocalReady))
                        throw new InvalidOperationException("本机准备状态已改变，请重新准备。");
                    ReleasePendingMatch();
                    if (relayConnection?.Matches(local.V3TunnelPlayerId, endpoint) != true)
                    {
                        relayConnection?.Dispose();
                        relayConnection = new V3TunnelConnection(local.V3TunnelPlayerId, endpoint);
                    }
                    next = new V3LocalTunnelBridge(relayConnection,
                        humans.Values.Select(s => (s.V3TunnelPlayerId, (ushort)s.RemotePort)));
                    next.Start();
                }
            }
            var map = LocalMap ?? new GameMapInfo { DisplayName = launch.Map, IsLightCone = session.IsLightCone };
            var config = new NetworkMatchSessionConfig
            {
                PlayerNames = Array.AsReadOnly(humans.Keys.ToArray()),
                TunnelName = tunnel.Name, TunnelVersion = tunnel.Version, TunnelPingMs = tunnel.PingMs,
                OfficialMapId = map.IsOfficial && map.Id.Length != 0 && map.DisplayName == launch.Map ? map.Id : "-",
                LocalPlayerName = CurrentNick, IsHost = session.IsHost, GameId = launch.Id, GuestReady = launch.LocalReady,
                LocalPort = local.RemotePort, TunnelIp = v3 ? "127.0.0.1" : ip.ToString(),
                TunnelPort = next?.LocalBridgePort ?? tunnel.Port
            };
            if ((session.UsesFullOptions ? RoomMapFile.PublicNameOf(map) : map.DisplayName) != launch.Map)
                throw new InvalidOperationException("房间地图已变更，请重新开始。");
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
                if (v3 && !session.UsesFullOptions)
                    await irc.SendCtcpNoticeAsync(session.Room.ChannelName, "CY" + start, coalesceKey: "cystart:" + session.Room.ChannelName).ConfigureAwait(false);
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
                pendingMatch = (config, session.MatchOptions);
                next = null;
                // The committed game owns its frozen roster. A JOIN/PART received after START
                // belongs to the next game and must survive the asynchronous handoff.
                if (!session.UsesFullOptions) active.Slots = session.Slots.Select(s => s.Copy()).ToArray();
                if (active.IsHost) active.HostReadyRevision++;
                if (active.UsesFullOptions) active.PreviousGame = launch.Id;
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
