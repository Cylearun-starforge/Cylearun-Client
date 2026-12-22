using System.Net;
using System.Text;
using System.Text.Json;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using static Cylearun.Core.Net.CnCNet.CnCNetProtocol;

namespace Cylearun.Core.Net.CnCNet;

public sealed class CnCNetRoomSession
{
    public MultiplayerRoomInfo Room { get; init; } = new();
    public bool IsHost { get; init; }
    public bool IsReady { get; internal set; }
    public CnCNetTunnelInfo? Tunnel { get; internal set; }
    public IReadOnlyList<PlayerSlot> Slots { get; internal set; } = Array.Empty<PlayerSlot>();

    internal CnCNetRoomSession Snapshot() => new()
    {
        Room = Room.Copy(), IsHost = IsHost, IsReady = IsReady, Tunnel = Tunnel?.Copy(),
        Slots = Slots.Select(s => s.Copy()).ToArray()
    };
}

public sealed class CnCNetLobbyCoordinator : IDisposable, IAsyncDisposable
{
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private readonly object gate = new();
    private readonly CnCNetIrcClient irc;
    private readonly CnCNetTunnelService service;
    private readonly Dictionary<string, MultiplayerRoomInfo> rooms = new(IgnoreCase);
    private readonly Dictionary<string, HashSet<string>> users = new(IgnoreCase);
    private readonly Dictionary<string, CnCNetTunnelInfo> tunnels = new(IgnoreCase);
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim stateWriter = new(1);
    private CnCNetRoomSession? active;
    private V3LocalTunnelBridge? bridge;
    private string? cache;
    private int disposed;
    private string? fragmentId;
    private readonly StringBuilder fragments = new();
    private LaunchData? pending;
    private int lastGame;

    public string ActiveLobbyChannel { get; private set; } = YrChatChannel;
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

    public CnCNetLobbyCoordinator(CnCNetIrcClient? client = null, CnCNetTunnelService? tunnelService = null)
    {
        irc = client ?? new();
        service = tunnelService ?? new();
        irc.Connected += message => ConnectionStateChanged?.Invoke(true, message);
        irc.Disconnected += reason =>
        {
            lock (gate) { rooms.Clear(); users.Clear(); ResetRoom(); }
            RoomsUpdated?.Invoke(Rooms);
            RoomStateChanged?.Invoke(null);
            ConnectionStateChanged?.Invoke(false, reason);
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
        irc.CtcpReceived += (target, nick, message, notice) => _ = ObserveAsync(ReceiveAsync(target, nick, message));
        _ = MaintainAsync(lifetime.Token);
    }

    private async Task ObserveAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (Exception ex) { if (disposed == 0) JoinError?.Invoke(ex.Message); }
    }

    private async Task MaintainAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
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

    public async Task ConnectAsync(string displayUsername, string? preferredIrcNick, string? tunnelCachePath,
        CancellationToken ct = default)
    {
        cache = tunnelCachePath;
        var refresh = ObserveAsync(RefreshTunnelsAsync(cache, ct));
        await irc.ConnectAsync(SanitizeIrcNickname(displayUsername, preferredIrcNick), DefaultGameVersion, ct).ConfigureAwait(false);
        await irc.JoinChannelAsync(YrChatChannel, YrChatChannelKey).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await irc.JoinChannelAsync(YrGamesChannel).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await irc.JoinChannelAsync(CylearunChannel).ConfigureAwait(false);
        await refresh.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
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
        if (channel != YrChatChannel && channel != CylearunChannel)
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

    private void ResetRoom()
    {
        active = null;
        pending = null;
        fragmentId = null;
        fragments.Clear();
        lastGame = 0;
        bridge?.Dispose();
        bridge = null;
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
                room.PlayerNames = snapshot.OrderByDescending(n => IgnoreCase.Equals(n, room.HostName)).ToArray();
                room.CurrentPlayers = snapshot.Length;
                var slots = active.Slots.Where(s => s.State != SlotState.Human || set.Contains(s.Username)).ToList();
                foreach (string name in room.PlayerNames)
                {
                    if (slots.Any(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, name))) continue;
                    var player = new PlayerSlot { State = SlotState.Human, Username = name, ColorIndex = -1,
                        IsHost = IgnoreCase.Equals(name, room.HostName), IsLocalPlayer = IgnoreCase.Equals(name, CurrentNick) };
                    int empty = slots.FindIndex(s => s.State == SlotState.Empty);
                    if (empty < 0) slots.Add(player);
                    else slots[empty] = player;
                }
                active.Slots = slots;
                session = active.Snapshot();
            }
        }
        UsersUpdated?.Invoke(channel, snapshot);
        if (session == null) return;
        RoomStateChanged?.Invoke(session);
        if (session.IsHost && nick != null && !IgnoreCase.Equals(nick, CurrentNick))
            _ = ObserveAsync(SendStateAsync(session));
    }

    private Task AdvertiseAsync(MultiplayerRoomInfo room, bool closed = false) =>
        irc.SendCtcpNoticeAsync(room.IsOfficialYrChannel ? YrGamesChannel : CylearunChannel,
            BuildCtcpGame(room.GameVersion, room.MaxPlayers, room.ChannelName, room.RoomName, room.IsLocked,
                room.HasPassword, closed, room.PlayerNames, room.MapName, room.GameMode, room.TunnelAddress,
                room.SkillLevel, room.MapSha1, difficulty: room.Difficulty));

    public async Task CreateRoomAsync(string roomName, int maxPlayers, string? customPassword, CnCNetTunnelInfo? tunnel,
        string mapName, string mapSha1, string gameMode, CancellationToken ct = default)
    {
        if (maxPlayers is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(maxPlayers));
        string channel = GenerateGameChannelName();
        var room = new MultiplayerRoomInfo
        {
            RoomId = channel, ChannelName = channel, RoomName = roomName, HostName = CurrentNick,
            PlayerNames = new[] { CurrentNick }, MaxPlayers = maxPlayers, HasPassword = !string.IsNullOrWhiteSpace(customPassword),
            MapName = mapName, MapSha1 = mapSha1, GameMode = gameMode, GameVersion = DefaultGameVersion,
            IsOfficialYrChannel = ActiveLobbyChannel == YrChatChannel, TunnelAddress = tunnel?.EndpointKey ?? "[DYN]",
            IsDynamicTunnel = tunnel == null, TunnelName = tunnel?.Name ?? "", PingMs = tunnel?.PingMs ?? -1
        };
        await EnterAsync(new() { Room = room, IsHost = true, Tunnel = tunnel?.Copy() }, customPassword, ct).ConfigureAwait(false);
    }

    public async Task JoinRoomAsync(MultiplayerRoomInfo room, string? customPassword = null, CancellationToken ct = default)
    {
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
        if (!IsValidGameRoomChannelName(channel) || new[] { YrChatChannel, YrGamesChannel, CylearunChannel }.Contains(channel, IgnoreCase))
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
                await irc.SendRawAsync($"MODE {channel} +ntkl {key} {room.MaxPlayers}").ConfigureAwait(false);
                await irc.SendRawAsync($"TOPIC {channel} :{ProtocolRevision};{DefaultGameId}").ConfigureAwait(false);
                if (ActiveRoom?.Room.ChannelName == channel) await AdvertiseAsync(room).ConfigureAwait(false);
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

    public async Task ToggleReadyAsync()
    {
        CnCNetRoomSession session;
        lock (gate)
        {
            var current = active ?? throw new InvalidOperationException("No room.");
            current.IsReady = !current.IsReady;
            foreach (var slot in current.Slots.Where(x => x.IsLocalPlayer)) slot.IsReady = current.IsReady;
            session = current.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        await irc.SendCtcpNoticeAsync(session.Room.ChannelName, session.IsReady ? "READY 1" : "READY 0").ConfigureAwait(false);
    }

    public async Task ToggleLockAsync()
    {
        var session = RequireRoom(true);
        bool locked = !session.Room.IsLocked;
        await irc.SendRawAsync($"MODE {session.Room.ChannelName} {(locked ? "+i" : "-i")}").ConfigureAwait(false);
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

    public Task BroadcastRoomStateAsync(IReadOnlyList<PlayerSlot> slots, string mapName, string gameMode)
    {
        if (slots.Count > 8) throw new ArgumentOutOfRangeException(nameof(slots));
        CnCNetRoomSession session;
        lock (gate)
        {
            if (active is not { IsHost: true }) throw new InvalidOperationException("Host required.");
            active.Slots = slots.Select(s => s.Copy()).ToArray();
            active.Room.MapName = mapName;
            active.Room.GameMode = gameMode;
            session = active.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        return SendStateAsync(session);
    }

    // Only shared fields cross IRC. Local identity and network ports are assigned at the receiving end.
    private sealed record Seat(SlotState S, string N, string F, int C, int P, PlayerTeam T,
        BotDifficulty D, string B, bool R, string Clan, string Title);
    private sealed record LaunchData(int Id, int Seed, GameMatchOptions Options, string Map);
    private sealed record Fragment(string Id, int Offset, int Total, string Data);
    private sealed record State(string Map, string Mode, string Tunnel, bool Locked, Seat[] Slots, LaunchData? Launch);

    private async Task SendStateAsync(CnCNetRoomSession session)
    {
        await stateWriter.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsCurrent(session)) return;
            await WriteStateAsync(session, null, lifetime.Token).ConfigureAwait(false);
            if (IsCurrent(session)) await AdvertiseAsync(session.Room).ConfigureAwait(false);
        }
        finally { stateWriter.Release(); }
    }

    private bool IsCurrent(CnCNetRoomSession session)
    {
        lock (gate) return active?.Room.ChannelName == session.Room.ChannelName && disposed == 0;
    }

    private async Task WriteStateAsync(CnCNetRoomSession session, LaunchData? launch, CancellationToken ct)
    {
        var room = session.Room;
        var state = new State(room.MapName, room.GameMode, room.TunnelAddress, room.IsLocked,
            session.Slots.Select(s => new Seat(s.State, s.Username, s.FactionId, s.ColorIndex, s.SpawnLocation,
                s.Team, s.Difficulty, s.BotStyle, s.IsReady, s.Clan, s.Title)).ToArray(), launch);
        var json = JsonSerializer.Serialize(state);
        if (json.Length > 16384) throw new InvalidOperationException("Room state too large.");
        ct.ThrowIfCancellationRequested();
        if (!IsCurrent(session)) throw new InvalidOperationException("Room has changed.");
        if (json.Length <= 340) await irc.SendCtcpNoticeAsync(room.ChannelName, "CYSTATE " + json).ConfigureAwait(false);
        else
        {
            // System.Text.Json escapes non-ASCII by default. Keep headroom for server prefixes.
            string id = Guid.NewGuid().ToString("N")[..8];
            for (int i = 0; i < json.Length; i += 210)
            {
                ct.ThrowIfCancellationRequested();
                if (!IsCurrent(session)) throw new InvalidOperationException("Room has changed.");
                string chunk = json.Substring(i, Math.Min(210, json.Length - i));
                var part = new Fragment(id, i, json.Length, Convert.ToBase64String(Encoding.ASCII.GetBytes(chunk)));
                await irc.SendCtcpNoticeAsync(room.ChannelName, "CYSTATE " + JsonSerializer.Serialize(part)).ConfigureAwait(false);
            }
        }
    }

    private async Task ReceiveAsync(string channel, string nick, string message)
    {
        if (IgnoreCase.Equals(channel, YrGamesChannel) || IgnoreCase.Equals(channel, CylearunChannel))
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
        lock (gate)
        {
            if (active == null || !IgnoreCase.Equals(channel, active.Room.ChannelName)) return;
            if (message is "READY 1" or "READY 0")
            {
                foreach (var s in active.Slots.Where(s => s.State == SlotState.Human && IgnoreCase.Equals(s.Username, nick)))
                    s.IsReady = message.EndsWith('1');
            }
            else
            {
                if (active.IsHost || !IgnoreCase.Equals(nick, active.Room.HostName)) return;
                if (message.StartsWith("CYSTATE {\"Id\"", StringComparison.Ordinal))
                {
                    var part = JsonSerializer.Deserialize<Fragment>(message[8..]);
                    if (part == null || part.Total is < 1 or > 16384) return;
                    string chunk = Encoding.ASCII.GetString(Convert.FromBase64String(part.Data));
                    if (part.Offset == 0) { fragmentId = part.Id; fragments.Clear(); }
                    if (fragmentId != part.Id || fragments.Length != part.Offset || part.Offset + chunk.Length > part.Total) return;
                    fragments.Append(chunk);
                    if (fragments.Length != part.Total) return;
                    message = "CYSTATE " + fragments;
                    fragmentId = null;
                    fragments.Clear();
                }
                if (message.StartsWith("CYSTATE ", StringComparison.Ordinal))
                {
                    var state = JsonSerializer.Deserialize<State>(message[8..]);
                    if (state == null || state.Slots.Length > 8) return;
                    var slots = state.Slots.Select(s => new PlayerSlot
                    {
                        State = s.S, Username = s.N, FactionId = s.F, ColorIndex = s.C, SpawnLocation = s.P,
                        Team = s.T, Difficulty = s.D, BotStyle = s.B, IsReady = s.R, Clan = s.Clan, Title = s.Title,
                        IsHost = s.S == SlotState.Human && IgnoreCase.Equals(nick, s.N),
                        IsLocalPlayer = s.S == SlotState.Human && IgnoreCase.Equals(CurrentNick, s.N)
                    }).ToArray();
                    active.Slots = slots;
                    active.IsReady = slots.Any(s => s.IsLocalPlayer && s.IsReady);
                    active.Room.MapName = state.Map;
                    active.Room.GameMode = state.Mode;
                    active.Room.IsLocked = state.Locked;
                    active.Room.TunnelAddress = state.Tunnel;
                    active.Room.IsDynamicTunnel = state.Tunnel == "[DYN]";
                    active.Tunnel = tunnels.GetValueOrDefault(state.Tunnel);
                    ResolveTunnel(active.Room, tunnels);
                    pending = state.Launch;
                }
                else if (message.StartsWith("STARTV2 ", StringComparison.Ordinal) ||
                    message.StartsWith("STARTV3 ", StringComparison.Ordinal) || message.StartsWith("CYSTARTV3 ", StringComparison.Ordinal))
                {
                    if (!int.TryParse(message.Split(' ', ';')[1], out int id) || id <= 0 || id == lastGame) return;
                    if (pending != null && pending.Id != id) return;
                    launch = pending ?? new LaunchData(id, id, new GameMatchOptions { GameMode = active.Room.GameMode }, active.Room.MapName);
                    pending = null;
                    lastGame = id;
                }
                else return;
            }
            session = active.Snapshot();
        }
        RoomStateChanged?.Invoke(session);
        if (launch != null)
            await PrepareAsync(session, launch, message, lifetime.Token).ConfigureAwait(false);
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
        session.Tunnel = tunnel;
        session.Room.TunnelAddress = tunnel.EndpointKey;
        session.Room.IsDynamicTunnel = false;
        var launch = new LaunchData(Random.Shared.Next(1, int.MaxValue), randomSeed ?? Random.Shared.Next(),
            options, map?.DisplayName ?? "");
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
        // Keep state and START together so a concurrent slot update cannot replace the launch seed.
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
                LocalPlayerName = CurrentNick, IsHost = session.IsHost, GameId = launch.Id,
                LocalPort = local.RemotePort, TunnelIp = v3 ? "127.0.0.1" : ip.ToString(),
                TunnelPort = next?.LocalBridgePort ?? tunnel.Port
            };
            var ini = SpawnIniBuilder.BuildMatchIni(session.Slots, launch.Options, new GameMapInfo { DisplayName = launch.Map },
                randomSeed: launch.Seed, networkSession: config);
            if (ini.Sections.SelectMany(s => s.Entries).Any(e => e.Value.Any(char.IsControl)))
                throw new InvalidDataException("Invalid control character in match settings.");
            ct.ThrowIfCancellationRequested();
            if (!IsCurrent(session)) return;
            if (session.IsHost)
            {
                await irc.SendCtcpNoticeAsync(session.Room.ChannelName, start).ConfigureAwait(false);
                if (v3) await irc.SendCtcpNoticeAsync(session.Room.ChannelName, "CY" + start).ConfigureAwait(false);
            }
            lock (gate)
            {
                if (active?.Room.ChannelName != session.Room.ChannelName) return;
                bridge?.Dispose();
                bridge = next;
                next = null;
                active.Slots = session.Slots.Select(s => s.Copy()).ToArray();
            }
            MatchLaunchReady?.Invoke(ini, config, session.Room);
        }
        finally { next?.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed != 0) return;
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
        lifetime.Cancel();
        irc.Dispose();
        lock (gate) ResetRoom();
        lifetime.Dispose();
    }
}
