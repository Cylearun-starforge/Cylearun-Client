using System.Net;
using System.Net.Sockets;
using System.Text;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class RoomMapLobbyTests
{
    // SHA-1 test vectors for "abc" and "The quick brown fox jumps over the lazy dog".
    private const string Original = "a9993e364706816aba3e25717850c26c9cd0d89d";
    private const string NewMap = "2fd4e1c67a2d28fced849ee1bb76e7391b93eb12";
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(10));
    private CancellationToken Token => _timeout.Token;
    private CnCNetLobbyCoordinator _host = null!;
    private CnCNetLobbyCoordinator _guest = null!;
    private TcpClient _sender = null!;
    private TcpClient _receiver = null!;
    private StreamReader _input = null!;
    private StreamWriter _output = null!;

    [TestInitialize]
    public async Task Connect()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var servers = new[] { ("127.0.0.1", new[] { ((IPEndPoint)listener.LocalEndpoint).Port }) };
            async Task<(TcpClient, CnCNetLobbyCoordinator)> Register(string nick)
            {
                var client = new CnCNetIrcClient(servers, burstCapacity: 20, refillIntervalMs: 10);
                var lobby = new CnCNetLobbyCoordinator(client, initialAdvertiseDelayMs: 0, stateDebounceMs: 0);
                var connected = client.ConnectAsync(nick, "8.37", Token);
                var socket = await listener.AcceptTcpClientAsync(Token);
                await socket.GetStream().WriteAsync(Encoding.ASCII.GetBytes($":server 001 {nick} :Welcome\r\n"), Token);
                await connected.WaitAsync(Token);
                return (socket, lobby);
            }

            (_sender, _host) = await Register("Alice");
            (_receiver, _guest) = await Register("Bob");
            _input = new StreamReader(_sender.GetStream());
            _output = new StreamWriter(_receiver.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
            await _host.CreateRoomAsync("Test", 8, null, null, "冰天雪地", Original, "标准对决", Token);
            await _guest.JoinRoomAsync(_host.ActiveRoom!.Room, ct: Token);
            await ReadNotice("GAME");
        }
        finally { listener.Stop(); }
    }

    [TestCleanup]
    public void Close()
    {
        _host?.Dispose();
        _guest?.Dispose();
        _input?.Dispose();
        _output?.Dispose();
        _sender?.Dispose();
        _receiver?.Dispose();
        _timeout.Dispose();
    }

    private async Task<string> ReadNotice(string command)
    {
        while (await _input.ReadLineAsync().WaitAsync(Token) is { } line)
            if (line.Contains("\u0001" + command + " ")) return line;
        throw new EndOfStreamException();
    }

    private async Task<string> CreateLightConeRoom()
    {
        await _guest.LeaveActiveRoomAsync(Token);
        await _host.LeaveActiveRoomAsync(Token);
        await ReadNotice("GAME");
        _host.IsLightCone = true;
        await _host.CreateRoomAsync("Test", 8, null, null, "世仇", Original, "标准对决", Token);
        return await ReadNotice("GAME");
    }

    [TestMethod]
    public async Task AnIdenticalMapDoesNotAllowEitherClientToJoinTheOtherEngine()
    {
        var cy = _host.ActiveRoom!.Room;
        cy.MapName = "世仇";
        var advertisement = await CreateLightConeRoom();
        StringAssert.Contains(advertisement, "GAME B;LC-0.9.01.06;");
        Assert.AreEqual("8.37", cy.GameVersion);
        var errors = new List<string>();
        _guest.JoinError += errors.Add;
        await _guest.JoinRoomAsync(_host.ActiveRoom!.Room, ct: Token);
        Assert.IsNull(_guest.ActiveRoom);
        _guest.IsLightCone = true;
        await _guest.JoinRoomAsync(cy, ct: Token);
        Assert.IsNull(_guest.ActiveRoom);
        Assert.AreEqual(2, errors.Count);
        Assert.IsTrue(errors.All(e => e.Contains("版本")));
    }

    private async Task<PlayerSlot[]> PrepareHost()
    {
        await _host.ChangeTunnelAsync(new CnCNetTunnelInfo { Version = 3, Address = "127.0.0.1", Port = 50001 });
        await ReadNotice("CYMP");
        await ReadNotice("GAME");
        var channel = _host.ActiveRoom!.Room.ChannelName;
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {channel} :@Alice Bob\r\n:server 366 Alice {channel} :End\r\n"), Token);
        await HostReceivesReady(true);
        return _host.ActiveRoom!.Slots.ToArray();
    }

    [DataTestMethod]
    [DataRow(true, "READY 1")]
    [DataRow(false, "LCREADY 1")]
    public async Task AReadyNoticeFromTheOtherEngineCannotAuthorizeAStart(bool lightCone, string ready)
    {
        if (lightCone) await CreateLightConeRoom();
        var channel = _host.ActiveRoom!.Room.ChannelName;
        await _host.ChangeTunnelAsync(new CnCNetTunnelInfo { Version = 3, Address = "127.0.0.1", Port = 50001 });
        var received = new TaskCompletionSource<CnCNetRoomSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.RoomStateChanged += snapshot =>
        {
            if (snapshot?.Slots.Count == 2 && !snapshot.Room.PlayerNames.Contains("Carol")) received.TrySetResult(snapshot);
        };
        // PART gives a deterministic end marker after the legacy READY has been handled.
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {channel} :@Alice Bob Carol\r\n:server 366 Alice {channel} :End\r\n" +
            $":Bob!user@host NOTICE {channel} :\u0001{ready}\u0001\r\n:Carol!user@host PART {channel} :bye\r\n"), Token);
        var session = await received.Task.WaitAsync(Token);
        Assert.IsFalse(session.Slots.Single(s => s.Username == "Bob").IsReady);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.LaunchHostedMatchAsync(session.Slots, new(), new() { DisplayName = session.Room.MapName }, ct: Token));
    }

    private async Task HostReceivesReady(bool value)
    {
        var channel = _host.ActiveRoom!.Room.ChannelName;
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(CnCNetRoomSession? snapshot)
        {
            if (snapshot?.Slots.SingleOrDefault(s => s.Username == "Bob")?.IsReady == value) seen.TrySetResult();
        }
        _host.RoomStateChanged += Observe;
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":Bob!user@host NOTICE {channel} :\u0001READY {(value ? 1 : 0)}\u0001\r\n"), Token);
        await seen.Task.WaitAsync(Token);
        _host.RoomStateChanged -= Observe;
    }

    [TestMethod]
    public async Task LightConeSharesColorsWhenTheFirstRosterAlreadyIncludesAGuest()
    {
        await CreateLightConeRoom();
        _guest.IsLightCone = true;
        var room = _host.ActiveRoom!.Room;
        await _guest.JoinRoomAsync(room, ct: Token);
        var synced = new TaskCompletionSource<CnCNetRoomSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += s => { if (s != null) synced.TrySetResult(s); };
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {room.ChannelName} :@Alice Bob\r\n:server 366 Alice {room.ChannelName} :End\r\n"), Token);
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("LCMP"));
        var session = await synced.Task.WaitAsync(Token);
        Assert.AreEqual(0, session.Slots.Single(s => s.Username == "Alice").ColorIndex);
        Assert.AreEqual(1, session.Slots.Single(s => s.IsLocalPlayer).ColorIndex);
    }

    [TestMethod]
    [DataRow(false, 2)]
    [DataRow(true, 1)]
    public async Task LightConeBroadcastsTheFirstFreeColorIncludingAReplacedBotsColor(bool full, int expected)
    {
        await CreateLightConeRoom();
        _guest.IsLightCone = true;
        var room = _host.ActiveRoom!.Room;
        await _guest.JoinRoomAsync(room, ct: Token);
        var seats = new List<PlayerSlot> { new() { State = SlotState.Human, Username = "Alice", ColorIndex = 0 } };
        if (full)
            for (int i = 2; i <= 7; i++) seats.Add(new PlayerSlot { State = SlotState.Bot, ColorIndex = i });
        seats.Add(new PlayerSlot { State = SlotState.Bot, ColorIndex = 1 });
        await _host.BroadcastRoomStateAsync(seats, "世仇", "标准对决");
        await ReadNotice("LCMP");

        var synced = new TaskCompletionSource<CnCNetRoomSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += s => { if (s != null) synced.TrySetResult(s); };
        string channel = room.ChannelName;
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {channel} :@Alice\r\n:server 366 Alice {channel} :End\r\n" +
            $":Bob!user@host JOIN :{channel}\r\n"), Token);
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("LCMP"));
        var guest = await synced.Task.WaitAsync(Token);
        Assert.AreEqual(expected, _host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").ColorIndex);
        Assert.AreEqual(expected, guest.Slots.Single(s => s.IsLocalPlayer).ColorIndex);
        Assert.AreEqual(full ? 6 : 1, guest.Slots.Count(s => s.State == SlotState.Bot));
        Assert.AreEqual(guest.Slots.Count, guest.Slots.Select(s => s.ColorIndex).Distinct().Count());
    }

    [TestMethod]
    public async Task SwitchingEnginesInsideARoomInvalidatesGuestReadiness()
    {
        _guest.IsLightCone = true;
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
        StringAssert.Contains(error.Message, "版本");
        Assert.IsFalse(_guest.ActiveRoom!.IsReady);
    }

    [TestMethod]
    public async Task SwitchingTheHostEngineAfterTheSnapshotStopsTheQueuedStart()
    {
        var slots = await PrepareHost();
        bool sent = false;
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (outbound && line.Contains("\u0001CYMP ")) _host.IsLightCone = true;
            if (outbound && line.Contains("\u0001STARTV")) sent = true;
        };
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.LaunchHostedMatchAsync(slots, new(), new() { DisplayName = "冰天雪地" }, ct: Token));
        StringAssert.Contains(error.Message, "版本");
        Assert.IsFalse(sent);
    }

    [TestMethod]
    public async Task SwitchingTheGuestEngineAfterReadyStopsTheIncomingStart()
    {
        var slots = await PrepareHost();
        await _guest.ToggleReadyAsync();
        await _host.LaunchHostedMatchAsync(slots, new(), new() { DisplayName = "冰天雪地" }, ct: Token);
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.JoinError += message => failed.TrySetResult(message);
        _guest.MatchLaunchReady += (_, _, _) => failed.TrySetResult("unexpected launch");
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("CYMP"));
        _guest.IsLightCone = true;
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("STARTV3"));
        StringAssert.Contains(await failed.Task.WaitAsync(Token), "版本");
    }

    [TestMethod]
    public async Task ADirectoryVersionAloneCannotAuthorizeALegacySnapshotForLightCone()
    {
        var slots = await PrepareHost();
        await _guest.LeaveActiveRoomAsync(Token);
        _guest.IsLightCone = true;
        var stale = _host.ActiveRoom!.Room;
        stale.GameVersion = "LC-0.9.01.06";
        stale.IsOfficialYrChannel = true; // Even diagnostics must require a matching LC snapshot.
        await _guest.JoinRoomAsync(stale, ct: Token);
        await _guest.ToggleReadyAsync();
        await _host.LaunchHostedMatchAsync(slots, new(), new() { DisplayName = "冰天雪地" }, ct: Token);
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.JoinError += message => failed.TrySetResult(message);
        _guest.MatchLaunchReady += (_, _, _) => failed.TrySetResult("unexpected launch");
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("CYMP"));
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("STARTV3"));
        StringAssert.Contains(await failed.Task.WaitAsync(Token), "开局快照");
    }

    [TestMethod]
    public async Task StaleSeatOptionsCannotUndoGuestReadinessChanges()
    {
        var slots = await PrepareHost();
        await HostReceivesReady(false);
        await _host.BroadcastRoomStateAsync(slots, "冰天雪地", "新模式");
        Assert.IsFalse(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
        slots[1].IsReady = false;
        await HostReceivesReady(true);
        await _host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对决");
        Assert.IsTrue(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task NewSnapshotInvalidatesPreviousLaunchEvenWhenMapNameIsUnchanged(bool replay)
    {
        var slots = await PrepareHost();
        await _host.LaunchHostedMatchAsync(slots, new(), new GameMapInfo { DisplayName = "冰天雪地" }, ct: Token);
        var launch = await ReadNotice("CYMP");
        var start = await ReadNotice("STARTV3");
        await _host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对决", NewMap);
        var replacement = await ReadNotice("CYMP");
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.JoinError += message => failed.TrySetResult(message);
        _guest.MatchLaunchReady += (_, _, _) => failed.TrySetResult("unexpected launch");

        var lines = replay ? new[] { launch, replacement, launch, start } : new[] { launch, replacement, start };
        foreach (var line in lines)
            await _output.WriteLineAsync(":Alice!user@host " + line);

        StringAssert.Contains(await failed.Task.WaitAsync(Token), "开局快照");
        Assert.AreEqual(NewMap, _guest.ActiveRoom!.Room.MapSha1);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ChangingMapClearsTheHostSeatAndSendsGuestCancellation(bool onlyFinalMapDelivered)
    {
        var slots = await PrepareHost();
        slots[1].IsReady = true;
        using var notices = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        async Task ReadReady(string expected)
        {
            while (await notices.ReadLineAsync().WaitAsync(Token) is { } line)
            {
                if (!line.Contains("\u0001READY ")) continue;
                StringAssert.Contains(line, $"\u0001READY {expected}\u0001");
                return;
            }
            Assert.Fail("Missing READY notification.");
        }
        await _guest.ToggleReadyAsync();
        await ReadReady("1");
        await _host.BroadcastRoomStateAsync(slots, "围困之都", "标准对决", NewMap);
        if (onlyFinalMapDelivered)
        {
            // Stand in for the debounce window by delivering only the last of two edits.
            await ReadNotice("CYMP");
            slots[1].IsReady = false;
            await _host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对决", Original);
        }
        Assert.IsFalse(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
        var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += room => { if (room != null) received.TrySetResult(room.IsReady); };
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("CYMP"));
        Assert.IsFalse(await received.Task.WaitAsync(Token));
        await ReadReady("0");
        Assert.IsFalse(_guest.ActiveRoom!.IsReady);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AHostSeatFlagOrALateReadyClickCannotApproveAnEarlierLaunch(bool lateClick)
    {
        var slots = await PrepareHost();
        slots[1].IsReady = true;
        await _host.LaunchHostedMatchAsync(slots, new(), new GameMapInfo { DisplayName = "冰天雪地" }, ct: Token);
        var launch = await ReadNotice("CYMP");
        var start = await ReadNotice("STARTV3");
        var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += room =>
        {
            if (room?.Slots.Count == 2) received.TrySetResult(room.IsReady);
        };
        _guest.JoinError += message => failed.TrySetResult(message);
        _guest.MatchLaunchReady += (_, _, _) => failed.TrySetResult("unexpected launch");
        await _output.WriteLineAsync(":Alice!user@host " + launch);
        Assert.IsFalse(await received.Task.WaitAsync(Token));
        if (lateClick) await _guest.ToggleReadyAsync();
        await _output.WriteLineAsync(":Alice!user@host " + start);
        StringAssert.Contains(await failed.Task.WaitAsync(Token), "准备");
        Assert.AreEqual(lateClick, _guest.ActiveRoom!.IsReady);
    }

    [TestMethod]
    public async Task DeferredSeatBroadcastCannotSplitMapSnapshotAndStart()
    {
        var slots = await PrepareHost();
        void BroadcastWhileSending(bool outbound, string line)
        {
            if (!outbound || !line.Contains("\u0001CYMP ")) return;
            _host.RawIrcTraffic -= BroadcastWhileSending;
            _ = _host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对决");
        }
        _host.RawIrcTraffic += BroadcastWhileSending;
        await _host.LaunchHostedMatchAsync(slots, new(), new GameMapInfo { DisplayName = "冰天雪地" }, ct: Token);
        await ReadNotice("CYMP");
        StringAssert.Contains((await _input.ReadLineAsync().WaitAsync(Token))!, "\u0001STARTV3 ");
        await ReadNotice("CYMP");
    }

    [TestMethod]
    public async Task JoiningAnEightSeatRoomWithBotsKeepsEveryHumanInTheRoomSnapshot()
    {
        var humans = await PrepareHost();
        var slots = new List<PlayerSlot> { humans[0] };
        for (int i = 1; i <= 6; i++)
            slots.Add(new PlayerSlot { State = SlotState.Bot, ColorIndex = i, IsReady = true });
        slots.Add(humans[1]);
        await _host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对决");
        await ReadNotice("CYMP");

        var channel = _host.ActiveRoom!.Room.ChannelName;
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes($":Carol!user@host JOIN :{channel}\r\n"), Token);
        var update = await ReadNotice("CYMP");
        Assert.AreEqual(8, _host.ActiveRoom!.Slots.Count);

        var synced = new TaskCompletionSource<CnCNetRoomSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += s => { if (s != null) synced.TrySetResult(s); };
        await _output.WriteLineAsync(":Alice!user@host " + update);
        var guests = (await synced.Task.WaitAsync(Token)).Slots;
        CollectionAssert.AreEquivalent(new[] { "Alice", "Bob", "Carol" },
            guests.Where(s => s.State == SlotState.Human).Select(s => s.Username).ToArray());
        Assert.AreEqual(5, guests.Count(s => s.State == SlotState.Bot));
        Assert.IsFalse(guests.Single(s => s.Username == "Carol").IsReady);
    }

    [TestMethod]
    public async Task OldHostControlsCannotEraseAJustJoinedPlayer()
    {
        var old = await PrepareHost();
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var channel = _host.ActiveRoom!.Room.ChannelName;
        _host.RoomStateChanged += s =>
        {
            if (s?.Slots.Any(p => p.Username == "Carol") == true) joined.TrySetResult();
        };
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes($":Carol!user@host JOIN :{channel}\r\n"), Token);
        await joined.Task.WaitAsync(Token);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.BroadcastRoomStateAsync(old, "冰天雪地", "新模式"));
        CollectionAssert.AreEqual(new[] { "Alice", "Bob", "Carol" },
            _host.ActiveRoom!.Slots.Select(s => s.Username).ToArray());
        await _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, "冰天雪地", "新模式");
        Assert.AreEqual("新模式", _host.ActiveRoom.Room.GameMode);
    }

    [TestMethod]
    public async Task OldSlotsCannotStartAfterTheGuestCancels()
    {
        var slots = await PrepareHost();
        await HostReceivesReady(false);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _host.LaunchHostedMatchAsync(
            slots, new(), new GameMapInfo { DisplayName = "冰天雪地" }, ct: Token));
    }

    [DataTestMethod]
    [DataRow("cancel")]
    [DataRow("reconfirm")]
    [DataRow("leave")]
    public async Task GuestChangeDuringLaunchAbortsBeforeStart(string action)
    {
        var slots = await PrepareHost();
        var channel = _host.ActiveRoom!.Room.ChannelName;
        bool startSent = false, localLaunch = false;
        _host.MatchLaunchReady += (_, _, _) => localLaunch = true;
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (outbound && line.Contains("\u0001STARTV")) startSent = true;
        };
        void Interrupt(bool outbound, string line)
        {
            if (!outbound || !line.Contains("\u0001CYMP ")) return;
            _host.RawIrcTraffic -= Interrupt;
            if (action == "leave")
            {
                var left = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _host.RoomStateChanged += room =>
                {
                    if (room?.Slots.Any(s => s.Username == "Bob") == false) left.TrySetResult();
                };
                _sender.GetStream().Write(Encoding.ASCII.GetBytes($":Bob!user@host PART {channel} :bye\r\n"));
                left.Task.WaitAsync(Token).GetAwaiter().GetResult();
                return;
            }
            HostReceivesReady(false).GetAwaiter().GetResult();
            if (action == "reconfirm") HostReceivesReady(true).GetAwaiter().GetResult();
        }
        _host.RawIrcTraffic += Interrupt;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _host.LaunchHostedMatchAsync(
            slots, new(), new GameMapInfo { DisplayName = "冰天雪地" }, ct: Token));
        Assert.IsFalse(startSent);
        Assert.IsFalse(localLaunch);
    }

    [TestMethod]
    public async Task HostAbortsBeforeStartWhenMapChangesWhileLaunchIsBeingSent()
    {
        var slots = await PrepareHost();
        bool startSent = false;
        void ChangeMap(bool outbound, string line)
        {
            if (!outbound || !line.Contains("\u0001CYMP ")) return;
            _host.RawIrcTraffic -= ChangeMap;
            _ = _host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对决", NewMap);
        }
        _host.RawIrcTraffic += ChangeMap;
        _host.RawIrcTraffic += (outbound, line) => startSent |= outbound && line.Contains("\u0001STARTV3 ");
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _host.LaunchHostedMatchAsync(
            slots, new(), new GameMapInfo { DisplayName = "冰天雪地" }, ct: Token));
        Assert.IsFalse(startSent);
    }

    [TestMethod]
    public async Task HostChangeUpdatesDirectoryAndGuestRoomSnapshotTogether()
    {
        var synced = new TaskCompletionSource<MultiplayerRoomInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += s =>
        {
            if (s?.Room.MapName == "围困之都") synced.TrySetResult(s.Room);
        };
        var slots = Enumerable.Range(0, 8).Select(i => new PlayerSlot
        {
            State = i < 2 ? SlotState.Human : SlotState.Bot,
            Username = i == 0 ? "Alice" : i == 1 ? "Bob" : "",
            Clan = $"<星海舰队{i}>", Title = $"<先锋指挥官{i}>", ColorIndex = i, SpawnLocation = i + 1
        }).ToArray();
        await _host.BroadcastRoomStateAsync(slots, "围困之都", "标准对决", NewMap);
        var wire = await ReadNotice("CYMP");
        Assert.IsTrue(Encoding.UTF8.GetByteCount(wire) <= 510);
        await _output.WriteLineAsync(":Alice!user@host " + wire);
        var guestRoom = await synced.Task.WaitAsync(Token);
        Assert.AreEqual(NewMap, guestRoom.MapSha1);
        var advertisement = await ReadNotice("GAME");
        StringAssert.Contains(advertisement, ";围困之都;标准对决;");
        StringAssert.Contains(advertisement, ";" + NewMap + ";");
    }
}
