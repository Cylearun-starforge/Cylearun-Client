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

    private async Task<PlayerSlot[]> PrepareHost()
    {
        await _host.ChangeTunnelAsync(new CnCNetTunnelInfo { Version = 3, Address = "127.0.0.1", Port = 50001 });
        await ReadNotice("CYMP");
        await ReadNotice("GAME");
        return new[]
        {
            new PlayerSlot { State = SlotState.Human, Username = "Alice" },
            new PlayerSlot { State = SlotState.Human, Username = "Bob" }
        };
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
