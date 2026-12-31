using System.Net;
using System.Net.Sockets;
using System.Text;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;
using MessagePack;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed partial class RoomMapLobbyTests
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
    private readonly UdpClient _relay = new(new IPEndPoint(IPAddress.Loopback, 0));
    private readonly LocalMaster _directory = new();
    private HttpClient _master = null!;

    private sealed class LocalMaster : HttpMessageHandler
    {
        public string Entry { get; set; } = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(Entry) });
    }

    [TestInitialize]
    public async Task Connect()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var servers = new[] { ("127.0.0.1", new[] { ((IPEndPoint)listener.LocalEndpoint).Port }) };
            _directory.Entry = $"{_relay.Client.LocalEndPoint};Test;XX;Local;0;0;8;1;0;0;3;0";
            _master = new HttpClient(_directory);
            async Task<(TcpClient, CnCNetLobbyCoordinator)> Register(string nick)
            {
                var client = new CnCNetIrcClient(servers, burstCapacity: 20, refillIntervalMs: 10);
                var lobby = new CnCNetLobbyCoordinator(client, new CnCNetTunnelService(_master), initialAdvertiseDelayMs: 0, stateDebounceMs: 0);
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
        _master?.Dispose();
        _relay.Dispose();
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

    [DataTestMethod]
    [DataRow(-1, 0, 30, 10)]
    [DataRow(10000, 11, 30, 10)]
    [DataRow(10000, 0, 999, 10)]
    [DataRow(10000, 0, 30, 0)]
    public async Task InvalidRuleValuesCannotReplaceTheLastPublishedSnapshot(int credits, int units, int fps, int tech)
    {
        await PrepareRulesRoom(new GameMatchOptions());
        var original = _host.ActiveRoom!;
        var invalid = new GameMatchOptions { Credits = credits, UnitCount = units, Fps = fps, TechLevel = tech };
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.BroadcastRoomStateAsync(original.Slots, "冰天雪地", invalid));
        Assert.AreEqual(original.MatchOptions, _host.ActiveRoom!.MatchOptions);
        Assert.AreEqual(10000, _host.ActiveRoom!.MatchOptions!.Credits);
    }

    private async Task<string> CreateRulesRoom(GameMatchOptions options, bool lightCone = true, RoomMapFile? custom = null)
    {
        await _guest.LeaveActiveRoomAsync(Token);
        await _host.LeaveActiveRoomAsync(Token);
        await ReadNotice("GAME");
        _guest.IsLightCone = _host.IsLightCone = lightCone;
        var refresh = _guest.RefreshTunnelsAsync(ct: Token);
        var packet = await _relay.ReceiveAsync(Token);
        await _relay.SendAsync(packet.Buffer.AsMemory(0, 12), packet.RemoteEndPoint, Token);
        await refresh;
        if (custom != null) _host.LocalMap = custom.Map;
        await _host.CreateRoomAsync("Test", 8, null, _guest.Tunnels.Single(),
            custom?.Map.DisplayName ?? "冰天雪地", custom?.Sha1 ?? Original, options, Token);
        var advertisement = await ReadNotice("GAME");
        if (custom != null)
        {
            Assert.IsFalse(advertisement.Contains("我的私人账号"), advertisement);
            StringAssert.Contains(advertisement, ";自定义地图 0D47D2F4;");
        }
        StringAssert.Contains(advertisement, lightCone ? "GAME C;LC-0.9.01.06-R2;" : "GAME C;8.37-R2;");
        var game = advertisement.Split('\u0001')[1];
        Assert.IsTrue(CnCNetProtocol.TryParseCtcpGame("Alice", game, null, out _, out _));
        Assert.IsFalse(CnCNetProtocol.TryParseCtcpGame("Alice", game.Replace("GAME C;", "GAME B;"), null, out _, out _));
        var room = _host.ActiveRoom!.Room;
        await _guest.JoinRoomAsync(room, ct: Token);
        return room.ChannelName;
    }

    private async Task<CnCNetRoomSession> DeliverState(string line)
    {
        var received = new TaskCompletionSource<CnCNetRoomSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(CnCNetRoomSession? snapshot)
        {
            if (snapshot != null) received.TrySetResult(snapshot);
        }
        _guest.RoomStateChanged += Observe;
        await _output.WriteLineAsync(":Alice!user@host " + line);
        var result = await received.Task.WaitAsync(Token);
        _guest.RoomStateChanged -= Observe;
        return result;
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GuestsSeeAllRulesWithTheFirstRosterBeforeReadying(bool lightCone)
    {
        var chosen = new GameMatchOptions
        {
            GameMode = "小队对决", Credits = 25000, UnitCount = 5, Fps = 45, BattleTime = "18:00",
            FastGame = false, AllyInGame = false, BuildOnAlly = false, Crate = true, FreeRadar = true,
            AutoRepair = true, MultiEngineer = true, WarFog = true, HideLocation = true, DayNight = true,
            ExtremeWeather = true, McvRedeploy = false, Superweapons = true, NavalCombat = false, BrutalAi = true,
            TechLevel = 7, RuleHash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        };
        var channel = await CreateRulesRoom(chosen, lightCone);
        chosen.Credits = 10000;
        Assert.IsTrue(_guest.ActiveRoom!.UsesFullOptions);
        Assert.IsNull(_guest.ActiveRoom.MatchOptions);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {channel} :@Alice Bob\r\n:server 366 Alice {channel} :End\r\n"), Token);
        var session = await DeliverState(await ReadNotice(lightCone ? "LCMP" : "CYMP"));
        var options = session.MatchOptions!;
        Assert.AreEqual("小队对决", options.GameMode);
        Assert.AreEqual(25000, options.Credits);
        Assert.AreEqual(5, options.UnitCount);
        Assert.AreEqual(45, options.Fps);
        Assert.AreEqual("18:00", options.BattleTime);
        Assert.IsFalse(options.FastGame || options.AllyInGame || options.BuildOnAlly);
        Assert.IsTrue(options.Crate && options.FreeRadar && options.AutoRepair && options.MultiEngineer);
        Assert.IsTrue(options.WarFog && options.HideLocation && options.DayNight && options.ExtremeWeather);
        Assert.IsFalse(options.McvRedeploy || options.NavalCombat);
        Assert.IsTrue(options.Superweapons && options.BrutalAi);
        Assert.AreEqual(7, options.TechLevel);
        Assert.AreEqual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", options.RuleHash);
        options.Credits = 50000;
        Assert.AreEqual(25000, _guest.ActiveRoom.MatchOptions!.Credits);
        Assert.AreEqual(25000, _host.ActiveRoom!.MatchOptions!.Credits);
    }

    private async Task<CnCNetRoomSession> PrepareRulesRoom(GameMatchOptions options)
    {
        var channel = await CreateRulesRoom(options);
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {channel} :@Alice Bob\r\n:server 366 Alice {channel} :End\r\n"), Token);
        return await DeliverState(await ReadNotice("LCMP"));
    }

    [TestMethod]
    public async Task TaggedNickChangesKeepTheHostAndSeatButRequireNewReadiness()
    {
        var before = await PrepareRulesRoom(new());
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        Assert.IsTrue(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
        var newNames = new List<string>();
        _host.UsersUpdated += (channel, names) =>
        {
            if (channel != before.Room.ChannelName) return;
            newNames.Clear();
            newNames.AddRange(names);
        };
        var renamed = "@account=playerA :Alice!u@h NICK :AliceNew\r\n@account=playerB :Bob!u@h NICK :BobNew\r\n";
        await _sender.GetStream().WriteAsync(Encoding.UTF8.GetBytes(renamed), Token);
        await RelayGuestNotice("PRIVMSG #cylearun :barrier");
        Assert.AreEqual("AliceNew", _host.CurrentNick);
        CollectionAssert.AreEquivalent(new[] { "AliceNew", "BobNew" }, newNames);
        var room = _host.ActiveRoom!;
        Assert.AreEqual("AliceNew", room.Room.HostName);
        Assert.IsTrue(room.Slots.Single(s => s.Username == "AliceNew").IsHost);
        Assert.IsFalse(room.Slots.Single(s => s.Username == "BobNew").IsReady);
        Assert.AreEqual(before.Slots.Single(s => s.Username == "Bob").ColorIndex,
            room.Slots.Single(s => s.Username == "BobNew").ColorIndex);

        var refreshed = new TaskCompletionSource<CnCNetRoomSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += updated =>
        {
            if (updated?.Slots.Any(s => s.Username == "BobNew") == true) refreshed.TrySetResult(updated);
        };
        await _output.WriteAsync(renamed);
        var guest = await refreshed.Task.WaitAsync(Token);
        Assert.AreEqual("AliceNew", guest.Room.HostName);
        Assert.IsFalse(guest.IsReady);
        Assert.IsTrue(guest.Slots.Single(s => s.Username == "BobNew").IsLocalPlayer);
    }

    private async Task RelayGuestNotice(string line)
    {
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Observe(bool outbound, string raw)
        {
            if (!outbound && raw == "PING :after-notice") handled.TrySetResult();
        }
        _host.RawIrcTraffic += Observe;
        await _sender.GetStream().WriteAsync(Encoding.UTF8.GetBytes(
            $":Bob!user@host {line}\r\nPING :after-notice\r\n"), Token);
        await handled.Task.WaitAsync(Token);
        _host.RawIrcTraffic -= Observe;
    }

    private async Task<string> ReadGuestNotice(StreamReader input, string command)
    {
        while (await input.ReadLineAsync().WaitAsync(Token) is { } line)
            if (line.Contains("\u0001" + command + " ")) return line;
        throw new EndOfStreamException();
    }

    private static CnCNetLobbyCoordinator.CympState DecodeState(string line) =>
        MessagePackSerializer.Deserialize<CnCNetLobbyCoordinator.CympState>(
            Convert.FromBase64String(line.Split('\u0001')[1].Split(' ')[1]),
            MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray));

    [TestMethod]
    public async Task OnlyValidCurrentGuestStatusChangesTheStandardSnapshot()
    {
        var session = await PrepareRulesRoom(new());
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        var ready = await ReadGuestNotice(input, "LCREADY");
        string Notice(string status) => $"NOTICE {session.Room.ChannelName} :\u0001LCREADY {status}\u0001";
        Assert.AreEqual(Notice("1 2 0 0"), ready);
        await RelayGuestNotice(ready);
        PlayerSlot Bob() => _host.ActiveRoom!.Slots.Single(s => s.Username == "Bob");
        Assert.IsTrue(Bob().IsReady);
        await RelayGuestNotice(Notice("0 2 0 2"));
        Assert.IsFalse(Bob().IsReady);
        Assert.AreEqual(RoomReadyBlocker.MapMismatch, Bob().ReadyBlocker);
        foreach (var invalid in new[] { "1 2 0 1", "1 1 0 0", "1 2 123 0", "1 2 0", "1 2 0 0 extra", "0 2 0 5", "0 2 0 00", "2 2 0 3" })
        {
            await RelayGuestNotice(Notice(invalid));
            Assert.IsFalse(Bob().IsReady, invalid);
            Assert.AreEqual(RoomReadyBlocker.MapMismatch, Bob().ReadyBlocker, invalid);
        }
        var wire = await ReadNotice("LCMP");
        Assert.IsNull(DecodeState(wire).Packed);
        var received = await DeliverState(wire);
        Assert.AreEqual(RoomReadyBlocker.MapMismatch, received.Slots.Single(s => s.Username == "Bob").ReadyBlocker);
        Assert.IsFalse(received.IsReady);
    }

    // SHA-256 of the default CRLF MultiplayerDialogSettings overlay (both alliance values set to yes).
    private const string DefaultRulesHash = "a90dbf09be64084bf531d1586daf78190445afdaa7a260f948f9d742f8fda4c4";

    [TestMethod]
    public async Task GuestPrechecksFirstSnapshotMapRefreshAndHostChangesBeforeReady()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var map = new GameMapInfo { DisplayName = "冰天雪地", FilePath = Path.Combine(root.FullName, "private-name.map") };
            var options = new GameMatchOptions { RuleHash = DefaultRulesHash };
            using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            await _guest.RefreshReadinessMapsAsync(root.FullName, Array.Empty<GameMapInfo>());
            var session = await PrepareRulesRoom(options);
            async Task ExpectStatus(string fields, RoomReadyBlocker expected)
            {
                var line = await ReadGuestNotice(input, "LCREADY");
                Assert.AreEqual($"NOTICE {session.Room.ChannelName} :\u0001LCREADY {fields}\u0001", line);
                await RelayGuestNotice(line);
                var bob = _host.ActiveRoom!.Slots.Single(s => s.Username == "Bob");
                Assert.AreEqual(expected, bob.ReadyBlocker);
                Assert.IsFalse(bob.IsReady);
                var echoed = await DeliverState(await ReadNotice("LCMP"));
                Assert.AreEqual(expected, echoed.Slots.Single(s => s.IsLocalPlayer).ReadyBlocker);
                Assert.IsFalse(echoed.IsReady);
            }
            await ExpectStatus("0 2 0 1", RoomReadyBlocker.MissingMap);
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
            var blocked = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options, map, ct: Token));
            StringAssert.Contains(blocked.Message, "Bob");
            await _guest.RefreshReadinessMapsAsync(root.FullName, Array.Empty<GameMapInfo>()); // No duplicate notice.
            File.WriteAllText(map.FilePath, "The quick brown fox jumps over the lazy dog");
            await _guest.RefreshReadinessMapsAsync(root.FullName, new[] { map });
            await ExpectStatus("0 2 0 2", RoomReadyBlocker.MapMismatch);
            await _host.BroadcastRoomStateAsync(_host.ActiveRoom!.Slots, map.DisplayName, options, NewMap);
            await DeliverState(await ReadNotice("LCMP"));
            await ExpectStatus("0 3 0 0", RoomReadyBlocker.None);
            await _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, map.DisplayName, options with { BrutalAi = true });
            await DeliverState(await ReadNotice("LCMP"));
            await ExpectStatus("0 4 0 3", RoomReadyBlocker.RuleMismatch);
            await _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, map.DisplayName, options);
            await DeliverState(await ReadNotice("LCMP"));
            await ExpectStatus("0 5 0 0", RoomReadyBlocker.None);
            await _host.ChangeTunnelAsync(new CnCNetTunnelInfo { Address = "127.0.0.2", Port = 50001, Version = 3 });
            await DeliverState(await ReadNotice("LCMP"));
            await ExpectStatus("0 6 0 4", RoomReadyBlocker.TunnelUnavailable);
            var queuedSeats = _host.ActiveRoom.Slots;
            await _host.ChangeTunnelAsync(session.Tunnel!);
            await DeliverState(await ReadNotice("LCMP"));
            await ExpectStatus("0 7 0 0", RoomReadyBlocker.None);
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
            // A queued seat selection can predate the READY update. Launch must use the current guest status.
            await _host.LaunchHostedMatchAsync(queuedSeats, options, map, 1234, Token);
            var launch = DecodeState(await ReadNotice("LCMP"));
            Assert.IsTrue(launch.LaunchId > 0);
            var guest = launch.Slots.Single(s => s.N == "Bob");
            Assert.IsTrue(guest.R);
            Assert.AreEqual(RoomReadyBlocker.None, guest.Blocker);
            await ReadNotice("STARTV3");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task UnnamedCustomMapKeepsFilenamesLocalAndRenamedCopiesCanReadyAndLaunch()
    {
        const string map = "[Basic]\nMultiplayerOnly=1\nGameMode=standard\n[Header]\nWaypoint1=259,82\nWaypoint2=234,56";
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var host = root.CreateSubdirectory("host");
            var guest = root.CreateSubdirectory("guest");
            File.WriteAllText(Path.Combine(host.CreateSubdirectory("Maps/Custom").FullName, "我的私人账号.map"), map);
            var catalog = new MapCatalogService();
            var hostMaps = catalog.LoadCustomMaps(host.FullName);
            using var selected = RoomMapFile.OpenSelected(hostMaps, hostMaps.Single());
            Assert.AreEqual("我的私人账号", selected.Map.DisplayName);
            await _guest.RefreshReadinessMapsAsync(guest.FullName, Array.Empty<GameMapInfo>());
            var options = new GameMatchOptions { RuleHash = DefaultRulesHash };
            var channel = await CreateRulesRoom(options, lightCone: false, custom: selected);
            await _host.BroadcastRoomStateAsync(_host.ActiveRoom!.Slots, selected.Map.DisplayName, options, selected.Sha1);
            Assert.AreEqual("自定义地图 0D47D2F4", DecodeState(await ReadNotice("CYMP")).Map);
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {channel} :@Alice Bob\r\n:server 366 Alice {channel} :End\r\n"), Token);
            await DeliverState(await ReadNotice("CYMP"));
            using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            var blocked = await ReadGuestNotice(input, "READY");
            Assert.AreEqual($"NOTICE {channel} :\u0001READY 0 2 0 1\u0001", blocked);
            await RelayGuestNotice(blocked);
            await DeliverState(await ReadNotice("CYMP"));
            var path = Path.Combine(guest.CreateSubdirectory("Maps/Custom").FullName, "renamed.map");
            File.WriteAllText(path, map);
            var guestMaps = catalog.LoadCustomMaps(guest.FullName);
            await _guest.RefreshReadinessMapsAsync(guest.FullName, guestMaps);
            var recovered = await ReadGuestNotice(input, "READY");
            Assert.AreEqual($"NOTICE {channel} :\u0001READY 0 2 0 0\u0001", recovered);
            await RelayGuestNotice(recovered);
            await DeliverState(await ReadNotice("CYMP"));
            _guest.LocalMap = _guest.ActiveRoom!.VerifiedMap;
            Assert.AreEqual(path, _guest.LocalMap?.FilePath);
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(input, "READY 1"));
            var started = new TaskCompletionSource<Ini.IniDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            _guest.MatchLaunchReady += (ini, _, _) => started.TrySetResult(ini);
            await _host.LaunchHostedMatchAsync(_host.ActiveRoom.Slots, options, selected.Map, 1234, Token);
            var launch = await ReadNotice("CYMP");
            Assert.AreEqual("自定义地图 0D47D2F4", DecodeState(launch).Map);
            await DeliverState(launch);
            await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("STARTV3"));
            var spawn = await started.Task.WaitAsync(Token);
            using var opened = RoomMapFile.OpenForLaunch(guestMaps, _guest.ActiveRoom!.Room, _host.ActiveRoom!.Room, spawn);
            Assert.AreEqual(path, opened.Map.FilePath);
        }
        finally { root.Delete(true); }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SameAuthoredTitleButDifferentTerrainStaysMismatchedUntilRescanned(bool replacedBeforeProbe)
    {
        const string map = "[Basic]\nName=Shallows\nMultiplayerOnly=1\nGameMode=standard\n[Header]\nWaypoint1=259,82\nWaypoint2=234,56";
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var file = Path.Combine(root.CreateSubdirectory("Maps/Custom").FullName, "浅滩.map");
            File.WriteAllText(file, map.Replace("259,82", "256,82"));
            var catalog = new MapCatalogService();
            var host = root.CreateSubdirectory("host");
            File.WriteAllText(Path.Combine(host.CreateSubdirectory("Maps/Custom").FullName, "我的私人账号.map"), map);
            var hostMaps = catalog.LoadCustomMaps(host.FullName);
            using var selected = RoomMapFile.OpenSelected(hostMaps, hostMaps.Single());
            await _guest.RefreshReadinessMapsAsync(root.FullName, catalog.LoadCustomMaps(root.FullName));
            if (replacedBeforeProbe) File.WriteAllText(file, map);
            var options = new GameMatchOptions { RuleHash = DefaultRulesHash };
            var channel = await CreateRulesRoom(options, lightCone: false);
            _host.LocalMap = selected.Map;
            await _host.BroadcastRoomStateAsync(_host.ActiveRoom!.Slots, selected.PublicName, options, selected.Sha1);
            var snapshot = DecodeState(await ReadNotice("CYMP"));
            Assert.IsFalse(snapshot.Map.Contains("我的私人账号"));
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {channel} :@Alice Bob\r\n:server 366 Alice {channel} :End\r\n"), Token);
            await DeliverState(await ReadNotice("CYMP"));
            using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            var blocked = await ReadGuestNotice(input, "READY");
            Assert.AreEqual($"NOTICE {channel} :\u0001READY 0 3 0 2\u0001", blocked);
            Assert.AreEqual("自定义地图 006F7035", snapshot.Map);
            await RelayGuestNotice(blocked);
            await DeliverState(await ReadNotice("CYMP"));
            if (!replacedBeforeProbe) File.WriteAllText(file, map);
            await _guest.RefreshReadinessMapsAsync(root.FullName, catalog.LoadCustomMaps(root.FullName));
            Assert.AreEqual($"NOTICE {channel} :\u0001READY 0 3 0 0\u0001", await ReadGuestNotice(input, "READY"));
            Assert.AreEqual(file, _guest.ActiveRoom!.VerifiedMap?.FilePath);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task AStatusOvertakenByANewerSnapshotIsReportedForTheCurrentRevision()
    {
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.RefreshReadinessMapsAsync("", Array.Empty<GameMapInfo>());
        await PrepareRulesRoom(new());
        var late = await ReadGuestNotice(input, "LCREADY");
        StringAssert.EndsWith(late, "LCREADY 0 2 0 1\u0001");
        await _host.BroadcastRoomStateAsync(_host.ActiveRoom!.Slots, "世仇", new GameMatchOptions(), NewMap);
        await RelayGuestNotice(late);
        Assert.AreEqual(RoomReadyBlocker.None, _host.ActiveRoom.Slots.Single(s => s.Username == "Bob").ReadyBlocker);
        await DeliverState(await ReadNotice("LCMP"));
        var current = await ReadGuestNotice(input, "LCREADY");
        StringAssert.EndsWith(current, "LCREADY 0 3 0 1\u0001");
        await RelayGuestNotice(current);
        Assert.AreEqual(RoomReadyBlocker.MissingMap, _host.ActiveRoom.Slots.Single(s => s.Username == "Bob").ReadyBlocker);
    }

    [TestMethod]
    public async Task HostCannotSilentlySwitchToADifferentRelayAtLaunch()
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
        using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        _directory.Entry = $"{other.Client.LocalEndPoint};Test;XX;Local;0;0;8;1;0;0;3;0";
        var refresh = _host.RefreshTunnelsAsync(ct: Token);
        var ping = await other.ReceiveAsync(Token);
        await other.SendAsync(ping.Buffer, ping.RemoteEndPoint, Token);
        await refresh;
        Assert.IsNull(_host.ActiveRoom!.Tunnel);
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.LaunchHostedMatchAsync(_host.ActiveRoom.Slots, options, new GameMapInfo { DisplayName = "冰天雪地" }, ct: Token));
        StringAssert.Contains(error.Message, "中继");
        await _host.ChangeTunnelAsync(_host.Tunnels.Single());
        Assert.IsFalse(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
    }

    [TestMethod]
    public async Task TunnelRefreshRevokesReadinessAndRestoringTheRelayRequiresANewReadyClick()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var map = new GameMapInfo { DisplayName = "冰天雪地", FilePath = Path.Combine(root.FullName, "private-name.map") };
            File.WriteAllText(map.FilePath, "abc");
            await PrepareRulesRoom(new GameMatchOptions { RuleHash = DefaultRulesHash });
            await _guest.RefreshReadinessMapsAsync(root.FullName, new[] { map });
            using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
            async Task Refresh(UdpClient relay, string expected)
            {
                _directory.Entry = $"{relay.Client.LocalEndPoint};Test;XX;Local;0;0;8;1;0;0;3;0";
                var refresh = _guest.RefreshTunnelsAsync(ct: Token);
                var ping = await relay.ReceiveAsync(Token);
                await relay.SendAsync(ping.Buffer, ping.RemoteEndPoint, Token);
                await refresh;
                Assert.IsFalse(_guest.ActiveRoom!.IsReady);
                var line = await ReadGuestNotice(input, "LCREADY");
                StringAssert.EndsWith(line, $"\u0001LCREADY 0 2 0 {expected}\u0001");
                await RelayGuestNotice(line);
                await DeliverState(await ReadNotice("LCMP"));
            }
            using var other = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            await Refresh(other, "4");
            Assert.IsNull(_guest.ActiveRoom!.Tunnel);
            Assert.AreEqual(RoomReadyBlocker.TunnelUnavailable, _host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").ReadyBlocker);
            await Refresh(_relay, "0");
            Assert.IsNotNull(_guest.ActiveRoom.Tunnel);
            Assert.IsFalse(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
            await _guest.ToggleReadyAsync();
            Assert.IsTrue(_guest.ActiveRoom.IsReady);
        }
        finally { root.Delete(true); }
    }

    [DataTestMethod]
    [DataRow("mode")]
    [DataRow("rules")]
    [DataRow("hash")]
    public async Task OnlyReadinessForTheLatestPublishedRulesCounts(string change)
    {
        var options = new GameMatchOptions { GameMode = "标准对决" };
        var before = await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        var click = new RoomLaunchReadiness(before);
        await _guest.SetGuestReadyAsync(click);
        var ready = await ReadGuestNotice(input, "LCREADY");
        await RelayGuestNotice(ready);
        Assert.IsTrue(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);

        if (change == "mode") options.GameMode = "RandomWar";
        if (change == "rules") options.Superweapons = true;
        if (change == "hash") options.RuleHash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        await _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, "冰天雪地", options);
        Assert.IsFalse(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
        await RelayGuestNotice(ready);
        await RelayGuestNotice($"NOTICE {before.Room.ChannelName} :\u0001LCREADY 1\u0001");
        Assert.IsFalse(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
        var after = await DeliverState(await ReadNotice("LCMP"));
        Assert.IsFalse(after.IsReady);
        Assert.IsFalse(click.Matches(after));
        Assert.AreEqual(options, after.MatchOptions);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.SetGuestReadyAsync(click));
        await ReadGuestNotice(input, "LCREADY 0");
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
        Assert.IsTrue(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
    }

    [DataTestMethod]
    [DataRow("mode")]
    [DataRow("rules")]
    [DataRow("map")]
    [DataRow("seat")]
    public async Task HostCannotStartWithAnUnpublishedChange(string change)
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        var slots = _host.ActiveRoom!.Slots;
        Assert.IsTrue(slots.Single(s => s.Username == "Bob").IsReady);
        var map = new GameMapInfo { DisplayName = change == "map" ? "世仇" : "冰天雪地" };
        if (change == "mode") options.GameMode = "标准对决";
        if (change == "rules") options.NavalCombat = false;
        if (change == "seat") slots[1].FactionId = "soviet";
        var sent = false;
        _host.RawIrcTraffic += (outbound, line) =>
            sent |= outbound && (line.Contains("\u0001LCMP ") || line.Contains("\u0001STARTV"));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.LaunchHostedMatchAsync(slots, options, map, ct: Token));
        Assert.IsFalse(sent);
    }

    [TestMethod]
    public async Task EditingSeatsRequiresNewReadinessButRepeatingTheSameSnapshotDoesNot()
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        var original = await ReadGuestNotice(input, "LCREADY");
        await RelayGuestNotice(original);
        var seats = _host.ActiveRoom!.Slots;
        await _host.BroadcastRoomStateAsync(seats, "冰天雪地", options);
        Assert.IsTrue((await DeliverState(await ReadNotice("LCMP"))).IsReady);
        seats.Single(s => s.Username == "Bob").FactionId = "soviet";
        await _host.BroadcastRoomStateAsync(seats, "冰天雪地", options);
        Assert.IsFalse((await DeliverState(await ReadNotice("LCMP"))).IsReady);
        await RelayGuestNotice(original);
        Assert.IsFalse(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
    }

    [TestMethod]
    public async Task AReadyClickBindsTheExactSeatConfigurationEvenIfTheRevisionIsReused()
    {
        var snapshot = await PrepareRulesRoom(new());
        var click = new RoomLaunchReadiness(snapshot);
        var bob = snapshot.Slots.Single(s => s.IsLocalPlayer);
        bob.IsReady = true;
        bob.Title = "先锋";
        Assert.IsTrue(click.Matches(snapshot));
        bob.FactionId = "observer";
        Assert.IsFalse(click.Matches(snapshot));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _guest.SetGuestReadyAsync(new RoomLaunchReadiness(snapshot)));
    }

    [DataTestMethod]
    [DataRow("hash")]
    [DataRow("time")]
    [DataRow("mode")]
    public async Task InvalidRuleInputCannotReplaceThePublishedSnapshot(string invalid)
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        _host.LocalMap = new GameMapInfo { DisplayName = "冰天雪地", Modes = new[] { "标准对决-传统" } };
        var bad = invalid switch
        {
            "hash" => options with { RuleHash = "deadbeef" },
            "time" => options with { BattleTime = "25:00" },
            _ => options with { GameMode = "无效模式" }
        };
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.BroadcastRoomStateAsync(_host.ActiveRoom!.Slots, "冰天雪地", bad));
        Assert.AreEqual(options, _host.ActiveRoom!.MatchOptions);
    }

    [TestMethod]
    public async Task ThePreviousReadyNoticeCannotStartARematch()
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        var original = await ReadGuestNotice(input, "LCREADY");
        await RelayGuestNotice(original);
        var seats = _host.ActiveRoom!.Slots;
        var map = new GameMapInfo { DisplayName = "冰天雪地" };
        await _host.LaunchHostedMatchAsync(seats, options, map, 1, Token);
        Assert.IsFalse(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
        await RelayGuestNotice(original);
        Assert.IsFalse(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.LaunchHostedMatchAsync(seats, options, map, 2, Token));
    }

    [TestMethod]
    public async Task ChangingTunnelRevokesReadinessAndAnUnknownTunnelBlocksANewClick()
    {
        await PrepareRulesRoom(new());
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        Assert.IsTrue(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
        await _host.ChangeTunnelAsync(new CnCNetTunnelInfo { Address = "127.0.0.2", Port = 50001, Version = 3 });
        var updated = await DeliverState(await ReadNotice("LCMP"));
        Assert.IsFalse(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
        Assert.IsFalse(updated.IsReady);
        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
        StringAssert.Contains(error.Message, "中继");
        Assert.IsFalse(_guest.ActiveRoom!.IsReady);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task GuestCanReadyForTheNextGameEvenWhenTheAcceptedStartFails(bool cancelBeforeStart)
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        await _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options,
            new GameMapInfo { DisplayName = "冰天雪地" }, 1, Token);
        await DeliverState(await ReadNotice("LCMP"));
        if (cancelBeforeStart) await _guest.ToggleReadyAsync();
        // Simulate a late START with a different endpoint from the one acknowledged.
        var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.JoinError += message => failed.TrySetResult(message);
        var start = (await ReadNotice("STARTV3")).Replace(_guest.Tunnels.Single().EndpointKey, "127.0.0.2:50001");
        await _output.WriteLineAsync(":Alice!user@host " + start);
        StringAssert.Contains(await failed.Task.WaitAsync(Token), cancelBeforeStart ? "准备" : "endpoint");
        Assert.IsFalse(_guest.ActiveRoom!.IsReady);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
        Assert.IsTrue(_host.ActiveRoom.Slots.Single(s => s.Username == "Bob").IsReady);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HostedMatchLocksTheRoomAndRestoresTheManualLockOnReturn(bool manuallyLocked)
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        var modes = new List<string>();
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (outbound && line.StartsWith("MODE ")) modes.Add(line.Split(' ')[2]);
        };
        if (manuallyLocked) await _host.ToggleLockAsync();
        Assert.IsFalse(_host.IsHostingMatch);
        bool editorDisabledBeforeStart = false;
        _host.RoomStateChanged += _ => editorDisabledBeforeStart = _host.IsHostingMatch;
        bool lockedOnWire = false;
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (outbound && line.Contains("\u0001STARTV3 ")) lockedOnWire = editorDisabledBeforeStart;
        };
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        NetworkMatchSessionConfig? queued = null;
        _host.MatchLaunchReady += (_, config, _) => queued = config;
        await _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options,
            new GameMapInfo { DisplayName = "冰天雪地" }, 1, Token);
        Assert.IsNotNull(queued);
        Assert.IsTrue(_host.ActiveRoom.Room.IsLocked);
        Assert.IsTrue(lockedOnWire);
        Assert.IsTrue(_host.IsHostingMatch);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, "冰天雪地", options with { Crate = true }));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _host.ToggleLockAsync());
        using var relay = _host.TakeMatchBridge(queued);
        await _host.FinishHostedMatchAsync(0);
        Assert.IsTrue(_host.ActiveRoom.Room.IsLocked);
        bool editedWhileUnlocking = false;
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (!outbound || !line.EndsWith(" -i")) return;
            try
            {
                _ = _host.BroadcastRoomStateAsync(_host.ActiveRoom!.Slots, "冰天雪地", options with { Crate = true });
                editedWhileUnlocking = true;
            }
            catch (InvalidOperationException) { }
        };
        await _host.FinishHostedMatchAsync(queued.GameId);
        await _host.FinishHostedMatchAsync(queued.GameId);
        Assert.AreEqual(manuallyLocked, _host.ActiveRoom.Room.IsLocked);
        Assert.IsFalse(_host.IsHostingMatch);
        Assert.IsFalse(editorDisabledBeforeStart);
        Assert.IsFalse(editedWhileUnlocking);
        CollectionAssert.AreEqual(manuallyLocked ? new[] { "+i" } : new[] { "+i", "-i" }, modes);
        await _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, "冰天雪地", options with { Crate = true });
        Assert.IsTrue(_host.ActiveRoom.MatchOptions!.Crate);
    }

    [TestMethod]
    public async Task AJoinAtTheCommittedStartDoesNotCancelTheHostOrOverwriteTheNewRoster()
    {
        var options = new GameMatchOptions();
        var channel = (await PrepareRulesRoom(options)).Room.ChannelName;
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        NetworkMatchSessionConfig? queued = null;
        MultiplayerRoomInfo? launchRoom = null;
        int ping = _host.ActiveRoom!.Tunnel!.PingMs;
        _host.MatchLaunchReady += (_, config, room) => (queued, launchRoom) = (config, room);
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.RoomStateChanged += s =>
        {
            if (s?.Slots.Any(p => p.Username == "Carol") == true) joined.TrySetResult();
        };
        bool redundantStart = false;
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (!outbound) return;
            if (line.Contains("\u0001CYSTARTV3 ")) redundantStart = true;
            if (!line.Contains("\u0001STARTV3 ")) return;
            _sender.GetStream().Write(Encoding.ASCII.GetBytes($":Carol!user@host JOIN :{channel}\r\n"));
            joined.Task.WaitAsync(Token).GetAwaiter().GetResult();
        };
        await _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options,
            new GameMapInfo { DisplayName = "冰天雪地" }, 1, Token);
        Assert.IsNotNull(queued);
        using var relay = _host.TakeMatchBridge(queued);
        Assert.IsNotNull(relay);
        Assert.IsFalse(redundantStart);
        Assert.IsTrue(_host.ActiveRoom.Slots.Any(p => p.Username == "Carol"));

        // The UI processes the launch after Carol has joined the next roster.
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var log = new SupportLog(folder.FullName, "0.5.0-dev.1", "developer");
            log.BeginMatch(MatchDiagnostics.ForMultiplayer(true, launchRoom!, queued));
            var report = log.CaptureReport().Text;
            StringAssert.Contains(report, "players=\"Alice,Bob\"");
            StringAssert.Contains(report, $"tunnel=\"Local\" protocol=V3 pingMs={ping}");
            Assert.IsFalse(report.Contains("Carol"));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task TheAutomaticLockIsReleasedWhenReadyIsWithdrawnBeforeStart()
    {
        var options = new GameMatchOptions();
        await PrepareRulesRoom(options);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await _guest.ToggleReadyAsync();
        await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY"));
        await _guest.ToggleReadyAsync();
        var cancel = await ReadGuestNotice(input, "LCREADY");
        var modes = new List<string>();
        bool sent = false;
        _host.RawIrcTraffic += (outbound, line) =>
        {
            if (!outbound) return;
            if (line.Contains("\u0001STARTV3 ")) sent = true;
            if (!line.StartsWith("MODE ")) return;
            modes.Add(line.Split(' ')[2]);
            if (line.EndsWith("+i")) RelayGuestNotice(cancel).GetAwaiter().GetResult();
        };
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, options,
                new GameMapInfo { DisplayName = "冰天雪地" }, 1, Token));
        Assert.IsFalse(sent);
        Assert.IsFalse(_host.ActiveRoom!.Room.IsLocked);
        CollectionAssert.AreEqual(new[] { "+i", "-i" }, modes);
    }

    [TestMethod]
    public async Task OnlyTheHostCanKickAPresentGuestAndServerConfirmationRemovesTheirSeat()
    {
        var channel = (await PrepareRulesRoom(new())).Room.ChannelName;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.KickPlayerAsync("Alice"));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _host.KickPlayerAsync("Alice"));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _host.KickPlayerAsync("Bob,Alice"));
        await _host.KickPlayerAsync("Bob");
        var kick = $"KICK {channel} Bob";
        while (await _input.ReadLineAsync().WaitAsync(Token) is { } line)
        {
            if (!line.StartsWith("KICK ")) continue;
            StringAssert.StartsWith(line, kick + " :");
            break;
        }
        Assert.AreEqual(2, _host.ActiveRoom!.Room.CurrentPlayers);
        var kicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomStateChanged += s => { if (s == null) kicked.TrySetResult(); };
        var confirmation = $":Alice!user@host {kick} :removed";
        await _output.WriteLineAsync(confirmation);
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(confirmation + "\r\n"), Token);
        await kicked.Task.WaitAsync(Token);
        await ReadNotice("LCMP");
        Assert.IsNull(_guest.ActiveRoom);
        Assert.AreEqual(1, _host.ActiveRoom.Room.CurrentPlayers);
        Assert.AreEqual("Alice", _host.ActiveRoom.Slots.Single().Username);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _host.KickPlayerAsync("Bob"));
    }

    [DataTestMethod]
    [DataRow("QUIT :closed")]
    [DataRow("PART")]
    public async Task HostDepartureBeforeNamesClearsMatchDirectoryAndReadiness(string command)
    {
        var channel = (await PrepareRulesRoom(new())).Room.ChannelName;
        await _guest.ToggleReadyAsync();
        var listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RoomsUpdated += rooms => { if (rooms.Count == 1) listed.TrySetResult(); };
        await _output.WriteLineAsync(":Alice!user@host " + await ReadNotice("GAME"));
        await listed.Task.WaitAsync(Token);
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RawIrcTraffic += (outbound, raw) =>
        {
            if (!outbound && raw == "PING :after-leave") handled.TrySetResult();
        };
        await _output.WriteLineAsync(":Alice!user@host " + (command == "PART" ? "PART " + channel : command));
        await _output.WriteLineAsync("PING :after-leave");
        await handled.Task.WaitAsync(Token);
        Assert.IsNull(_guest.ActiveRoom);
        Assert.AreEqual(0, _guest.Rooms.Count);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
    }

    [TestMethod]
    public async Task AnExpiredAdvertisementCannotLeaveAGuestAloneInANewChannel()
    {
        var channel = await CreateRulesRoom(new());
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _guest.RawIrcTraffic += (outbound, raw) =>
        {
            if (!outbound && raw == "PING :after-names") handled.TrySetResult();
        };
        await _output.WriteLineAsync($":server 353 Bob = {channel} :@Bob");
        await _output.WriteLineAsync($":server 366 Bob {channel} :End");
        await _output.WriteLineAsync("PING :after-names");
        await handled.Task.WaitAsync(Token);
        Assert.IsNull(_guest.ActiveRoom);
    }

    [TestMethod]
    public async Task GuestMayOnlyRequestOwnFreeColorStartFactionAndTeam()
    {
        var state = await PrepareRulesRoom(new());
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        var slot = state.Slots.Single(s => s.IsLocalPlayer);
        slot.FactionId = "fue";
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.RequestPlayerOptionsAsync(slot));
        slot.FactionId = "soviet";
        slot.ColorIndex = 0;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.RequestPlayerOptionsAsync(slot));
        slot.ColorIndex = 4;
        slot.Team = PlayerTeam.C;
        slot.SpawnLocation = 2;
        slot.Title = "不可改";
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _guest.RequestPlayerOptionsAsync(state.Slots.Single(s => s.IsHost)));
        await _guest.RequestPlayerOptionsAsync(slot);
        await RelayGuestNotice(await ReadGuestNotice(input, "LCOPT"));
        var updated = await DeliverState(await ReadNotice("LCMP"));
        foreach (var result in new[] { updated, _host.ActiveRoom! })
        {
            var bob = result.Slots.Single(s => s.Username == "Bob");
            Assert.AreEqual("soviet", bob.FactionId);
            Assert.AreEqual(PlayerTeam.C, bob.Team);
            Assert.AreEqual(4, bob.ColorIndex);
            Assert.AreEqual(2, bob.SpawnLocation);
            Assert.AreNotEqual("不可改", bob.Title);
            Assert.AreEqual("random", result.Slots.Single(s => s.Username == "Alice").FactionId);
        }
        slot.FactionId = "observer";
        await _guest.RequestPlayerOptionsAsync(slot);
        await RelayGuestNotice(await ReadGuestNotice(input, "LCOPT"));
        var observer = (await DeliverState(await ReadNotice("LCMP"))).Slots.Single(s => s.IsLocalPlayer);
        Assert.AreEqual("observer", observer.FactionId);
        Assert.AreEqual(0, observer.SpawnLocation);
    }

    [TestMethod]
    public async Task GuestMustWaitForTheAuthoritativeSeatBeforeReadying()
    {
        var snapshot = await PrepareRulesRoom(new());
        var slot = snapshot.Slots.Single(s => s.IsLocalPlayer);
        slot.FactionId = "soviet";
        await _guest.RequestPlayerOptionsAsync(slot);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
        Assert.IsFalse(_guest.ActiveRoom!.IsReady);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await RelayGuestNotice(await ReadGuestNotice(input, "LCOPT"));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
        var accepted = await DeliverState(await ReadNotice("LCMP"));
        Assert.AreEqual("soviet", accepted.Slots.Single(s => s.IsLocalPlayer).FactionId);
        await _guest.ToggleReadyAsync();
        Assert.IsTrue(_guest.ActiveRoom.IsReady);
    }

    [TestMethod]
    public async Task FreeForAllRejectsTeamSelectionOnBothSidesOfTheWire()
    {
        _host.LocalMap = _guest.LocalMap = new GameMapInfo
        {
            DisplayName = "冰天雪地", Modes = new[] { "自由混战" },
            ModeDefinitions = new[] { new GameModeDefinition { Id = "自由混战", ForceNoTeams = true } }
        };
        var snapshot = await PrepareRulesRoom(new GameMatchOptions { GameMode = "自由混战" });
        var slot = snapshot.Slots.Single(s => s.IsLocalPlayer);
        slot.Team = PlayerTeam.A;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.RequestPlayerOptionsAsync(slot));
        slot.Team = PlayerTeam.None;
        slot.ColorIndex = 5;
        await _guest.RequestPlayerOptionsAsync(slot);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        var valid = await ReadGuestNotice(input, "LCOPT");
        await RelayGuestNotice(valid[..^2] + "2\u0001");
        Assert.AreEqual(PlayerTeam.None, _host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").Team);
        Assert.AreEqual(1, _host.ActiveRoom.Slots.Single(s => s.Username == "Bob").ColorIndex);
        await RelayGuestNotice(valid);
        var synced = await DeliverState(await ReadNotice("LCMP"));
        Assert.AreEqual(5, synced.Slots.Single(s => s.IsLocalPlayer).ColorIndex);
    }

    [TestMethod]
    public async Task AnOverlappingHostEditRestoresTheAuthoritativeSeatBeforeANewReadyClick()
    {
        var options = new GameMatchOptions();
        var snapshot = await PrepareRulesRoom(options);
        var slot = snapshot.Slots.Single(s => s.IsLocalPlayer);
        slot.ColorIndex = 5;
        await _guest.RequestPlayerOptionsAsync(slot);
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        var seats = _host.ActiveRoom!.Slots;
        seats.Single(s => s.IsHost).ColorIndex = 5;
        await _host.BroadcastRoomStateAsync(seats, "冰天雪地", options);
        await RelayGuestNotice(await ReadGuestNotice(input, "LCOPT"));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
        string? error = null;
        _guest.JoinError += message => error = message;
        var synced = await DeliverState(await ReadNotice("LCMP"));
        Assert.AreEqual(1, synced.Slots.Single(s => s.IsLocalPlayer).ColorIndex);
        StringAssert.Contains(error, "席位");
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            _guest.SetGuestReadyAsync(new RoomLaunchReadiness(snapshot)));
        await _guest.ToggleReadyAsync();
        Assert.IsTrue(_guest.ActiveRoom!.IsReady);
    }

    [TestMethod]
    public async Task PendingSeatRequestDisablesFurtherEditsUntilConfirmation()
    {
        var snapshot = await PrepareRulesRoom(new());
        var notifications = new List<bool>();
        _guest.RoomStateChanged += state => notifications.Add(state?.HasPendingSeat == true);
        var slot = snapshot.Slots.Single(s => s.IsLocalPlayer);
        slot.ColorIndex = 4;
        await _guest.RequestPlayerOptionsAsync(slot);
        Assert.IsTrue(_guest.ActiveRoom!.HasPendingSeat);
        slot.ColorIndex = 5;
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.RequestPlayerOptionsAsync(slot));
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        await RelayGuestNotice(await ReadGuestNotice(input, "LCOPT"));
        var result = await DeliverState(await ReadNotice("LCMP"));
        Assert.AreEqual(4, result.Slots.Single(s => s.IsLocalPlayer).ColorIndex);
        Assert.IsFalse(result.HasPendingSeat);
        CollectionAssert.AreEqual(new[] { true, false }, notifications);
    }

    [TestMethod]
    public async Task FullRoomStateAndLaunchEachFitOneIrcLineWithAllEightPlayers()
    {
        var options = new GameMatchOptions
        {
            RuleHash = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        };
        var channel = await CreateRulesRoom(options);
        string[] nicks = { "Alice", "Bob", "FZbcqX8zhUX2n1y", "p7KfcAfwuXo62da", "HzaW5P36RLingKA",
            "BsgnDSHA1rphyze", "MeBRqUkwv4EKGCn", "r5qXNebJnnXgAxC" };
        var errors = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.JoinError += error => errors.TrySetResult(error);
        async Task<string> ReadBounded(string command)
        {
            var line = await await Task.WhenAny(ReadNotice(command), errors.Task);
            StringAssert.Contains(line, "\u0001" + command + " ");
            Assert.IsTrue(Encoding.UTF8.GetByteCount(":Alice!user@host " + line + "\r\n") <= 512, line);
            return line;
        }
        await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            $":server 353 Alice = {channel} :@{string.Join(" ", nicks)}\r\n:server 366 Alice {channel} :End\r\n"), Token);
        await ReadBounded("LCMP");
        string[] factions = { "random", "observer", "soviet", "allied", "yuri", "echo", "russian", "isaiah" };
        var slots = nicks.Select((name, i) => new PlayerSlot
        {
            State = SlotState.Human, Username = name, FactionId = factions[i],
            ColorIndex = i, SpawnLocation = i == 1 ? 0 : i + 1, Team = (PlayerTeam)(i % 5),
            Clan = $"<星海舰队{i}>", Title = $"<先锋指挥官{i}>"
        }).ToArray();
        await _host.BroadcastRoomStateAsync(slots, "冰天雪地", options);
        var state = await DeliverState(await ReadBounded("LCMP"));
        Assert.AreEqual(options, state.MatchOptions);
        CollectionAssert.AreEqual(nicks, state.Slots.Select(s => s.Username).ToArray());
        CollectionAssert.AreEqual(factions, state.Slots.Select(s => s.FactionId).ToArray());

        // The status occupies the faction byte's high nibble. Seats still take exactly 3 bytes each.
        for (int code = 1; code <= 4; code++)
        {
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":{nicks[code + 1]}!user@host NOTICE {channel} :\u0001LCREADY 0 3 0 {code}\u0001\r\n"), Token);
            var line = await ReadBounded("LCMP");
            if (code < 4) continue;
            var packed = DecodeState(line).Packed;
            Assert.IsNotNull(packed);
            Assert.AreEqual(24, packed.Seats.Length);
            CollectionAssert.AreEqual(new byte[] { 0x00, 0x01, 0x13, 0x22, 0x34, 0x45, 0x06, 0x07 },
                packed.Seats.Where((_, i) => i % 3 == 2).ToArray());
            var blocked = await DeliverState(line);
            CollectionAssert.AreEqual(factions, blocked.Slots.Select(s => s.FactionId).ToArray());
            CollectionAssert.AreEqual(new byte[] { 0, 0, 1, 2, 3, 4, 0, 0 },
                blocked.Slots.Select(s => (byte)s.ReadyBlocker).ToArray());
        }
        await _guest.ToggleReadyAsync();
        using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
        string ready = await ReadGuestNotice(input, "LCREADY");
        foreach (var name in nicks.Skip(2))
        {
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes($":{name}!user@host {ready}\r\n"), Token);
            if (Array.IndexOf(nicks, name) <= 5) await ReadBounded("LCMP");
        }
        await RelayGuestNotice(ready);
        await _host.LaunchHostedMatchAsync(slots, options, new GameMapInfo { DisplayName = "冰天雪地" }, 1234, Token);
        var launch = await DeliverState(await ReadBounded("LCMP"));
        Assert.AreEqual(8, launch.Slots.Count);
        Assert.IsTrue(launch.IsReady);
        await ReadBounded("STARTV3");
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
        await _host.BroadcastRoomStateAsync(slots, "冰天雪地", "新模式");
        Assert.IsTrue(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
        await _host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对决");
        Assert.IsFalse(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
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

#if DEBUG || DEVELOPER
    [TestMethod]
    public async Task GuestDiagnosticOverlaysSyncReadinessAndRejectIncludeDirectivesOverLoopback()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "INI", "Game Options"));
            string conYardPath = Path.Combine(root.FullName, "INI", "Game Options", "ConYard Start.ini");
            File.WriteAllText(conYardPath, "[Americans]\r\nStartInMultiplayer.WithConst=yes\r\n");
            File.WriteAllText(Path.Combine(root.FullName, "INI", "Game Options", "DebugMode.ini"),
                "[#include]\r\n9999=INI\\Debug\\DebugINI.ini\r\n");
            var map = new GameMapInfo { DisplayName = "冰天雪地", FilePath = Path.Combine(root.FullName, "ice.map") };
            File.WriteAllText(map.FilePath, "abc");

            var hostOverlays = new[] { @"INI\Game Options\ConYard Start.ini" };
            var options = new GameMatchOptions
            {
                RuleHash = MatchRuleFiles.Load(root.FullName, map, new GameMatchOptions(), network: true, hostOverlays).Hash
            };
            using var input = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            await _guest.RefreshReadinessMapsAsync(root.FullName, new[] { map });
            var session = await PrepareRulesRoom(options);

            async Task ExpectStatus(string fields, RoomReadyBlocker expected)
            {
                var line = await ReadGuestNotice(input, "LCREADY");
                Assert.AreEqual($"NOTICE {session.Room.ChannelName} :\u0001LCREADY {fields}\u0001", line);
                await RelayGuestNotice(line);
                var bob = _host.ActiveRoom!.Slots.Single(s => s.Username == "Bob");
                Assert.AreEqual(expected, bob.ReadyBlocker);
                Assert.IsFalse(bob.IsReady);
                var echoed = await DeliverState(await ReadNotice("LCMP"));
                Assert.AreEqual(expected, echoed.Slots.Single(s => s.IsLocalPlayer).ReadyBlocker);
                Assert.IsFalse(echoed.IsReady);
            }

            await ExpectStatus("0 2 0 3", RoomReadyBlocker.RuleMismatch);
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());

            _guest.DiagnosticOverlays = () => hostOverlays;
            await _guest.RefreshReadinessMapsAsync(root.FullName, new[] { map });
            await ExpectStatus("0 2 0 0", RoomReadyBlocker.None);
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
            Assert.IsTrue(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);

            // Editing the checked overlay on disk and refreshing readiness revokes ready status with RuleMismatch.
            File.WriteAllText(conYardPath, "[Americans]\r\nStartInMultiplayer.WithConst=no\r\n");
            await _guest.RefreshReadinessMapsAsync(root.FullName, new[] { map });
            await ExpectStatus("0 2 0 3", RoomReadyBlocker.RuleMismatch);

            // Restore matching content, re-ready, then switch to an [#include] overlay -> revokes readiness with RuleMismatch.
            File.WriteAllText(conYardPath, "[Americans]\r\nStartInMultiplayer.WithConst=yes\r\n");
            await _guest.RefreshReadinessMapsAsync(root.FullName, new[] { map });
            await ExpectStatus("0 2 0 0", RoomReadyBlocker.None);
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(input, "LCREADY 1"));
            Assert.IsTrue(_host.ActiveRoom!.Slots.Single(s => s.Username == "Bob").IsReady);
            _guest.DiagnosticOverlays = () => new[] { @"INI\Game Options\DebugMode.ini" };
            await _guest.RefreshReadinessMapsAsync(root.FullName, new[] { map });
            await ExpectStatus("0 2 0 3", RoomReadyBlocker.RuleMismatch);
        }
        finally { root.Delete(true); }
    }
#endif

    [TestMethod]
    public async Task CoopRoomValidatesGameOptionsRuleHashTransportsCustomSelectorsAndColorsAndLaunchesAfterGuestSeatChanges()
    {
        var hostDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "coop-host-" + Guid.NewGuid().ToString("N")));
        var guestDir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "coop-guest-" + Guid.NewGuid().ToString("N")));
        try
        {
            const string matchingGameOptions = @"[General]
Sides=盟军,回声,苏联,异端
InternalSideIndices=10,20,30,40
SpectatorInternalSideIndex=0
[RandomSelectors]
随机北方=1,2
[MPColors]
金黄=255,223,94,3
赤红=222,0,0,7
晶蓝=39,60,179,25";
            const string mismatchedGuestOptions = @"[General]
Sides=盟军,回声,苏联,异端
InternalSideIndices=20,10,30,40
SpectatorInternalSideIndex=0
[RandomSelectors]
随机北方=1,2
[MPColors]
金黄=255,223,94,3
赤红=222,0,0,7
晶蓝=39,60,179,25";

            foreach (var (dir, gameOpts) in new[] { (hostDir.FullName, matchingGameOptions), (guestDir.FullName, mismatchedGuestOptions) })
            {
                Directory.CreateDirectory(Path.Combine(dir, "Resources"));
                Directory.CreateDirectory(Path.Combine(dir, "INI", "Game Options"));
                Directory.CreateDirectory(Path.Combine(dir, "Maps", "Survival"));
                File.WriteAllText(Path.Combine(dir, "ruleslc.ini"), "[General]");
                File.WriteAllText(Path.Combine(dir, "Resources", "GameOptions.ini"), gameOpts);
                File.WriteAllText(Path.Combine(dir, "INI", "Game Options", "NavalCombat.ini"), "[GAYARD]\r\nTechLevel=11\r\n");
                File.WriteAllText(Path.Combine(dir, "INI", "Game Options", "NoSpawnPreview.ini"), "[General]\r\nSpy=1\r\n");
                File.WriteAllText(Path.Combine(dir, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Survival\SURVIVAL
[Survival]
UIName=绝境逢生
CoopDifficultyLevel=0
[Maps\Survival\SURVIVAL]
GameModes=Survival
MinPlayers=1
MaxPlayers=4
IsCoopMission=true
EnemyHouse0=0,11,4");
                File.WriteAllText(Path.Combine(dir, "Maps", "Survival", "SURVIVAL.map"),
                    "[Header]\r\nNumberStartingPoints=4\r\nWaypoint1=20,30\r\nWaypoint2=60,90\r\nWaypoint3=80,50\r\nWaypoint4=40,70\r\n[Basic]\r\nName=坚守-军事封锁\r\n");
            }

            var hostMap = new MapCatalogService().LoadSkirmishMaps(hostDir.FullName).Single();
            var guestMismatchMap = new MapCatalogService().LoadSkirmishMaps(guestDir.FullName).Single();
            string mapSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(hostMap.FilePath))).ToLowerInvariant();

            var baseOpts = new GameMatchOptions { GameMode = "Survival", NavalCombat = true };
            baseOpts.RuleHash = MatchRuleFiles.Load(hostDir.FullName, hostMap, baseOpts, network: true).Hash;

            using var guestOut = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            await _guest.RefreshReadinessMapsAsync(guestDir.FullName, new[] { guestMismatchMap });
            _host.LocalMap = hostMap;

            await _guest.LeaveActiveRoomAsync(Token);
            await _host.LeaveActiveRoomAsync(Token);
            await ReadNotice("GAME");
            _guest.IsLightCone = _host.IsLightCone = true;
            var refresh = _guest.RefreshTunnelsAsync(ct: Token);
            var packet = await _relay.ReceiveAsync(Token);
            await _relay.SendAsync(packet.Buffer.AsMemory(0, 12), packet.RemoteEndPoint, Token);
            await refresh;
            await _host.CreateRoomAsync("CoopTest", 8, null, _guest.Tunnels.Single(),
                hostMap.DisplayName, mapSha1, baseOpts, Token);
            await ReadNotice("GAME");
            var channel = _host.ActiveRoom!.Room.ChannelName;
            await _guest.JoinRoomAsync(_host.ActiveRoom.Room, ct: Token);
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {channel} :@Alice Bob\r\n:server 366 Alice {channel} :End\r\n"), Token);
            await DeliverState(await ReadNotice("LCMP"));

            // 1. Swapped InternalSideIndices on guest reports RuleMismatch and blocks Ready.
            var mismatchReady = await ReadGuestNotice(guestOut, "LCREADY");
            Assert.AreEqual($"NOTICE {channel} :\u0001LCREADY 0 2 0 3\u0001", mismatchReady);
            await RelayGuestNotice(mismatchReady);
            await DeliverState(await ReadNotice("LCMP"));
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());

            // 2. Align guest's GameOptions.ini -> blocker clears to None.
            File.WriteAllText(Path.Combine(guestDir.FullName, "Resources", "GameOptions.ini"), matchingGameOptions);
            var guestMap = new MapCatalogService().LoadSkirmishMaps(guestDir.FullName).Single();
            _guest.LocalMap = guestMap;
            await _guest.RefreshReadinessMapsAsync(guestDir.FullName, new[] { guestMap });
            var clearReady = await ReadGuestNotice(guestOut, "LCREADY");
            Assert.AreEqual($"NOTICE {channel} :\u0001LCREADY 0 2 0 0\u0001", clearReady);
            await RelayGuestNotice(clearReady);
            await DeliverState(await ReadNotice("LCMP"));

            // 3. Guest rejects observer, non-None team in co-op, unknown faction, and non-MPColors index,
            //    then submits custom [RandomSelectors] "selector:随机北方" and custom color index 25.
            foreach (var bad in new[]
            {
                new PlayerSlot { State = SlotState.Human, Username = "Bob", FactionId = "observer", ColorIndex = 7 },
                new PlayerSlot { State = SlotState.Human, Username = "Bob", FactionId = "allied", ColorIndex = 7, Team = PlayerTeam.B },
                new PlayerSlot { State = SlotState.Human, Username = "Bob", FactionId = "unknown_side", ColorIndex = 7 },
                new PlayerSlot { State = SlotState.Human, Username = "Bob", FactionId = "allied", ColorIndex = 12 }
            })
            {
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.RequestPlayerOptionsAsync(bad));
            }

            await _guest.RequestPlayerOptionsAsync(new PlayerSlot
            {
                State = SlotState.Human, Username = "Bob", FactionId = "selector:随机北方",
                ColorIndex = 25, SpawnLocation = 2, Team = PlayerTeam.None
            });
            var optNotice = await ReadGuestNotice(guestOut, "LCOPT");
            await RelayGuestNotice(optNotice);
            var afterGuestEdit = await DeliverState(await ReadNotice("LCMP"));
            var bobAfterEdit = afterGuestEdit.Slots.Single(s => s.Username == "Bob");
            Assert.AreEqual("selector:随机北方", bobAfterEdit.FactionId);
            Assert.AreEqual(25, bobAfterEdit.ColorIndex);
            Assert.AreEqual(PlayerTeam.None, bobAfterEdit.Team);

            // 4. PackedRoster round-trips custom side "异端", custom selector "selector:随机北方", and color index 25 when b64 > 400!
            var packedCandidates = new List<PlayerSlot>
            {
                new() { State = SlotState.Human, Username = "Alice", IsHost = true, FactionId = "异端", ColorIndex = 3, SpawnLocation = 1, Clan = new string('舰', 24), Title = new string('帅', 24) },
                new() { State = SlotState.Human, Username = "Bob", FactionId = "selector:随机北方", ColorIndex = 25, SpawnLocation = 2, Clan = new string('星', 24), Title = new string('将', 24) },
                new() { State = SlotState.Bot, FactionId = "异端", ColorIndex = 7, SpawnLocation = 3, BotStyle = new string('攻', 24) }
            };
            await _host.BroadcastRoomStateAsync(packedCandidates, hostMap.DisplayName, baseOpts, mapSha1);
            var packedWire = await ReadNotice("LCMP");
            Assert.IsNotNull(DecodeState(packedWire).Packed);
            var unpackedSession = await DeliverState(packedWire);
            Assert.AreEqual("异端", unpackedSession.Slots[0].FactionId);
            Assert.AreEqual("selector:随机北方", unpackedSession.Slots[1].FactionId);
            Assert.AreEqual(25, unpackedSession.Slots[1].ColorIndex);

            // 5. Remove extra bot so 2 humans remain with Team=None, guest readies, and host launches match cleanly (#190)!
            var finalSeats = new[]
            {
                new PlayerSlot { State = SlotState.Human, Username = "Alice", IsHost = true, FactionId = "异端", ColorIndex = 3, SpawnLocation = 1, Team = PlayerTeam.None },
                new PlayerSlot { State = SlotState.Human, Username = "Bob", FactionId = "selector:随机北方", ColorIndex = 25, SpawnLocation = 2, Team = PlayerTeam.None }
            };
            await _host.BroadcastRoomStateAsync(finalSeats, hostMap.DisplayName, baseOpts, mapSha1);
            await DeliverState(await ReadNotice("LCMP"));

            // Simulate guest editing spawn location right before readying (keeps Team=None via OnRoomSeatChanged).
            await _guest.RequestPlayerOptionsAsync(new PlayerSlot
            {
                State = SlotState.Human, Username = "Bob", FactionId = "selector:随机北方",
                ColorIndex = 25, SpawnLocation = 3, Team = PlayerTeam.None
            });
            await RelayGuestNotice(await ReadGuestNotice(guestOut, "LCOPT"));
            await DeliverState(await ReadNotice("LCMP"));

            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(guestOut, "LCREADY 1"));

            var hostLaunched = new TaskCompletionSource<Cylearun.Core.Ini.IniDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            var guestLaunched = new TaskCompletionSource<Cylearun.Core.Ini.IniDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            _host.MatchLaunchReady += (ini, _, _) => hostLaunched.TrySetResult(ini);
            _guest.MatchLaunchReady += (ini, _, _) => guestLaunched.TrySetResult(ini);

            var hostLaunchTask = _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, baseOpts, hostMap, randomSeed: 77, ct: Token);
            var launchState = await ReadNotice("LCMP");
            var startLine = await ReadNotice("STARTV3");
            await hostLaunchTask;

            await _output.WriteLineAsync(":Alice!user@host " + launchState);
            await _output.WriteLineAsync(":Alice!user@host " + startLine);

            var hostIni = await hostLaunched.Task.WaitAsync(Token);
            var guestIni = await guestLaunched.Task.WaitAsync(Token);

            Assert.AreEqual("2", hostIni.GetValue("Settings", "PlayerCount"));
            Assert.AreEqual("1", hostIni.GetValue("Settings", "AIPlayers"));
            Assert.AreEqual("False", hostIni.GetValue("Settings", "AutoSurrender"));
            Assert.AreEqual("40", hostIni.GetValue("Settings", "Side"));
            Assert.AreEqual("3", hostIni.GetValue("Settings", "Color"));
            CollectionAssert.Contains(new[] { "20", "30" }, hostIni.GetValue("Other1", "Side"));
            Assert.AreEqual("25", hostIni.GetValue("Other1", "Color"));
            Assert.AreEqual(hostIni.GetValue("Other1", "Side"), guestIni.GetValue("Settings", "Side"));
            Assert.AreEqual("1", hostIni.GetValue("Multi1_Alliances", "HouseAllyOne"));
            Assert.AreEqual("0", hostIni.GetValue("Multi2_Alliances", "HouseAllyOne"));
        }
        finally
        {
            hostDir.Delete(true);
            guestDir.Delete(true);
        }
    }

    [TestMethod]
    public async Task EightSeatLongCustomFactionsFitSingleIrcPacketAndSingleAllowedSideCoopNormalizesJoinersBeforeReady()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "coop-8p-" + Guid.NewGuid().ToString("N")));
        try
        {
            string[] eightLongSides =
            {
                "甲乙丙丁戊己庚辛壬癸子丑寅卯辰巳午未申酉",
                "乾坤屯蒙需讼师比小畜履泰否同人大有谦豫随",
                "蛊临观噬嗑贲剥复无妄大畜颐大过坎离咸恒遁",
                "大壮晋明夷家人睽蹇解损益夬姤萃升困井革鼎",
                "震艮渐归妹丰旅巽兑涣节中孚小过既济未济天",
                "地玄黄宇宙洪荒日月盈昃辰宿列张寒来暑往秋",
                "收冬藏闰余成岁律吕调阳云腾致雨露结为霜金",
                "生丽水玉出昆冈剑号巨阙珠称夜光果珍李柰菜"
            };
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Resources"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "INI", "Game Options"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Maps", "Survival"));
            File.WriteAllText(Path.Combine(dir.FullName, "ruleslc.ini"), "[General]");
            File.WriteAllText(Path.Combine(dir.FullName, "Resources", "GameOptions.ini"),
                "[General]\r\nSides=" + string.Join(",", eightLongSides) +
                "\r\nInternalSideIndices=10,11,12,13,14,15,16,17\r\n[RandomSelectors]\r\n" +
                "远征联军第一机动集群随机战术序列=0,1\r\n" +
                "[MPColors]\r\n" +
                string.Join("\r\n", Enumerable.Range(0, 8).Select(i => $"色{i}={10 * i},{20 * i},{30 * i},{20 + i}")));
            File.WriteAllText(Path.Combine(dir.FullName, "INI", "Game Options", "NavalCombat.ini"), "[GAYARD]\r\nTechLevel=11\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "INI", "Game Options", "NoSpawnPreview.ini"), "[General]\r\nSpy=1\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Survival\SoleSide
2=Maps\Survival\EightWide
[Survival]
UIName=绝境逢生
[Maps\Survival\SoleSide]
GameModes=Survival
MinPlayers=1
MaxPlayers=4
IsCoopMission=true
DisallowedPlayerSides=0,1,2,3,4,5,6
EnemyHouse0=0,20,4
[Maps\Survival\EightWide]
GameModes=Survival
MinPlayers=1
MaxPlayers=8
IsCoopMission=true");
            File.WriteAllText(Path.Combine(dir.FullName, "Maps", "Survival", "SoleSide.map"),
                "[Header]\r\nNumberStartingPoints=4\r\nWaypoint1=20,30\r\nWaypoint2=60,90\r\nWaypoint3=80,50\r\nWaypoint4=40,70\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "Maps", "Survival", "EightWide.map"),
                "[Header]\r\nNumberStartingPoints=8\r\n" +
                string.Join("\r\n", Enumerable.Range(1, 8).Select(i => $"Waypoint{i}={10 * i},{15 * i}")));

            var maps = new MapCatalogService().LoadSkirmishMaps(dir.FullName);
            var soleSideMap = maps.Single(m => m.Id == "SoleSide");
            var eightWideMap = maps.Single(m => m.Id == "EightWide");
            string soleSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(soleSideMap.FilePath))).ToLowerInvariant();
            string eightSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(eightWideMap.FilePath))).ToLowerInvariant();

            using var guestOut = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            await _guest.RefreshReadinessMapsAsync(dir.FullName, maps);
            _host.LocalMap = _guest.LocalMap = eightWideMap;

            await _guest.LeaveActiveRoomAsync(Token);
            await _host.LeaveActiveRoomAsync(Token);
            await ReadNotice("GAME");
            _guest.IsLightCone = _host.IsLightCone = true;
            var refresh = _guest.RefreshTunnelsAsync(ct: Token);
            var packet = await _relay.ReceiveAsync(Token);
            await _relay.SendAsync(packet.Buffer.AsMemory(0, 12), packet.RemoteEndPoint, Token);
            await refresh;

            var eightOpts = new GameMatchOptions { GameMode = "Survival", NavalCombat = true };
            eightOpts.RuleHash = MatchRuleFiles.Load(dir.FullName, eightWideMap, eightOpts, network: true).Hash;
            await _host.CreateRoomAsync("EightCustom", 8, null, _guest.Tunnels.Single(),
                eightWideMap.DisplayName, eightSha1, eightOpts, Token);
            await ReadNotice("GAME");
            var channel = _host.ActiveRoom!.Room.ChannelName;
            await _guest.JoinRoomAsync(_host.ActiveRoom.Room, ct: Token);
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {channel} :@Alice Bob\r\n:server 366 Alice {channel} :End\r\n"), Token);
            await DeliverState(await ReadNotice("LCMP"));

            // #224: 8 seats with 8 distinct 20-char nonrepeating CJK custom sides/selectors & colors 20..27 fit <= 510 IRC bytes!
            var eightRoster = Enumerable.Range(0, 8).Select(i => new PlayerSlot
            {
                State = i < 2 ? SlotState.Human : SlotState.Bot,
                Username = i == 0 ? "Alice" : (i == 1 ? "Bob" : ""),
                IsHost = i == 0,
                FactionId = i == 1 ? "selector:远征联军第一机动集群随机战术序列" : eightLongSides[i],
                ColorIndex = 20 + i,
                SpawnLocation = i + 1,
                Clan = new string('团', 20),
                Title = new string('勋', 20)
            }).ToArray();
            await _host.BroadcastRoomStateAsync(eightRoster, eightWideMap.DisplayName, eightOpts, eightSha1);
            var eightWire = await ReadNotice("LCMP");
            Assert.IsTrue(Encoding.UTF8.GetByteCount(eightWire) <= 510, $"Wire bytes: {Encoding.UTF8.GetByteCount(eightWire)}");
            Assert.IsNotNull(DecodeState(eightWire).Packed);
            var unpackedEight = await DeliverState(eightWire);
            Assert.AreEqual(eightLongSides[0], unpackedEight.Slots[0].FactionId);
            Assert.AreEqual("selector:远征联军第一机动集群随机战术序列", unpackedEight.Slots[1].FactionId);
            Assert.AreEqual(eightLongSides[7], unpackedEight.Slots[7].FactionId);
            Assert.AreEqual(27, unpackedEight.Slots[7].ColorIndex);

            // #223: Switch to SoleSide (only side 7 allowed) and simulate fresh join -> normalized to sole side before Ready!
            await _guest.LeaveActiveRoomAsync(Token);
            await _host.LeaveActiveRoomAsync(Token);
            await ReadNotice("GAME");
            _host.LocalMap = _guest.LocalMap = soleSideMap;
            var soleOpts = new GameMatchOptions { GameMode = "Survival", NavalCombat = true };
            soleOpts.RuleHash = MatchRuleFiles.Load(dir.FullName, soleSideMap, soleOpts, network: true).Hash;
            await _host.CreateRoomAsync("SoleCoop", 4, null, _guest.Tunnels.Single(),
                soleSideMap.DisplayName, soleSha1, soleOpts, Token);
            await ReadNotice("GAME");
            var soleChan = _host.ActiveRoom!.Room.ChannelName;
            await _guest.JoinRoomAsync(_host.ActiveRoom.Room, ct: Token);
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {soleChan} :@Alice Bob\r\n:server 366 Alice {soleChan} :End\r\n"), Token);
            var soleJoinSnap = await DeliverState(await ReadNotice("LCMP"));

            // Both Alice and Bob are normalized to sole allowed side 7 immediately on join!
            Assert.AreEqual(eightLongSides[7], soleJoinSnap.Slots.Single(s => s.Username == "Alice").FactionId);
            Assert.AreEqual(eightLongSides[7], soleJoinSnap.Slots.Single(s => s.Username == "Bob").FactionId);

            // Guest color-only edit succeeds using normalized sole side, and Ready -> Host launch succeeds!
            await _guest.RequestPlayerOptionsAsync(new PlayerSlot
            {
                State = SlotState.Human, Username = "Bob", FactionId = eightLongSides[7],
                ColorIndex = 25, SpawnLocation = 2, Team = PlayerTeam.None
            });
            await RelayGuestNotice(await ReadGuestNotice(guestOut, "LCOPT"));
            await DeliverState(await ReadNotice("LCMP"));
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(guestOut, "LCREADY 1"));

            var soleLaunchTask = _host.LaunchHostedMatchAsync(_host.ActiveRoom!.Slots, soleOpts, soleSideMap, randomSeed: 99, ct: Token);
            await ReadNotice("LCMP");
            await ReadNotice("STARTV3");
            await soleLaunchTask;
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [TestMethod]
    public async Task DisallowedPlayerColorsExcludesSharedEngineIdsAndRejectsSelectionWhenAllColorsAreBanned()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "color-ban-" + Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Resources"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "INI", "Game Options"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Maps", "Survival"));
            File.WriteAllText(Path.Combine(dir.FullName, "ruleslc.ini"), "[General]");
            File.WriteAllText(Path.Combine(dir.FullName, "INI", "Game Options", "NavalCombat.ini"), "[GAYARD]\r\nTechLevel=11\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "Resources", "GameOptions.ini"), @"[General]
Sides=盟军,苏联
InternalSideIndices=0,2
[MPColors]
金黄=255,223,94,3
浅金=255,240,120,3
赤红=222,0,0,7");
            File.WriteAllText(Path.Combine(dir.FullName, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Survival\DupColor
2=Maps\Survival\AllBanned
[Survival]
UIName=绝境逢生
[Maps\Survival\DupColor]
GameModes=Survival
MinPlayers=1
MaxPlayers=2
IsCoopMission=true
DisallowedPlayerColors=0
[Maps\Survival\AllBanned]
GameModes=Survival
MinPlayers=1
MaxPlayers=2
IsCoopMission=true
DisallowedPlayerColors=0,1,2");
            const string starts = "[Header]\r\nNumberStartingPoints=2\r\nWaypoint1=20,30\r\nWaypoint2=60,90\r\n";
            File.WriteAllText(Path.Combine(dir.FullName, "Maps", "Survival", "DupColor.map"), starts + "[Basic]\r\nName=DupColor\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "Maps", "Survival", "AllBanned.map"), starts + "[Basic]\r\nName=AllBanned\r\n");

            var maps = new MapCatalogService().LoadSkirmishMaps(dir.FullName);
            var dupMap = maps.Single(m => m.Id == "DupColor");
            var allBannedMap = maps.Single(m => m.Id == "AllBanned");
            string dupSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(dupMap.FilePath))).ToLowerInvariant();
            string allBannedSha1 = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(allBannedMap.FilePath))).ToLowerInvariant();

            await _guest.LeaveActiveRoomAsync(Token);
            await _host.LeaveActiveRoomAsync(Token);
            await ReadNotice("GAME");
            _guest.IsLightCone = _host.IsLightCone = true;
            var refresh = _guest.RefreshTunnelsAsync(ct: Token);
            var packet = await _relay.ReceiveAsync(Token);
            await _relay.SendAsync(packet.Buffer.AsMemory(0, 12), packet.RemoteEndPoint, Token);
            await refresh;

            await _guest.RefreshReadinessMapsAsync(dir.FullName, maps);
            _host.LocalMap = _guest.LocalMap = dupMap;
            var dupOpts = new GameMatchOptions { GameMode = "Survival", NavalCombat = true };
            dupOpts.RuleHash = MatchRuleFiles.Load(dir.FullName, dupMap, dupOpts, network: true).Hash;
            await _host.CreateRoomAsync("DupColorRoom", 2, null, _guest.Tunnels.Single(), dupMap.DisplayName, dupSha1, dupOpts, Token);
            await ReadNotice("GAME");
            var chan = _host.ActiveRoom!.Room.ChannelName;
            await _guest.JoinRoomAsync(_host.ActiveRoom.Room, ct: Token);
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {chan} :@Alice Bob\r\n:server 366 Alice {chan} :End\r\n"), Token);
            await DeliverState(await ReadNotice("LCMP"));

            // Position 0 (engine ID 3) is disallowed, so position 1 sharing engine ID 3 must ALSO be rejected.
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.RequestPlayerOptionsAsync(new PlayerSlot
            {
                State = SlotState.Human, Username = "Bob", FactionId = "allied", ColorIndex = 3, SpawnLocation = 2, Team = PlayerTeam.None
            }));

            // Switch to AllBanned where all palette positions 0,1,2 are disallowed: room must NOT restore banned colors.
            _host.LocalMap = _guest.LocalMap = allBannedMap;
            var allBannedOpts = new GameMatchOptions { GameMode = "Survival", NavalCombat = true };
            allBannedOpts.RuleHash = MatchRuleFiles.Load(dir.FullName, allBannedMap, allBannedOpts, network: true).Hash;
            await _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, allBannedMap.DisplayName, allBannedOpts, allBannedSha1);
            await DeliverState(await ReadNotice("LCMP"));

            foreach (int rejectedColor in new[] { 3, 7, -1 })
            {
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.RequestPlayerOptionsAsync(new PlayerSlot
                {
                    State = SlotState.Human, Username = "Bob", FactionId = "allied", ColorIndex = rejectedColor, SpawnLocation = 2, Team = PlayerTeam.None
                }));
            }

            Assert.ThrowsException<InvalidOperationException>(() =>
                RoomLaunchReadiness.CheckCapacity(_host.ActiveRoom.Room, allBannedMap, _host.ActiveRoom.Slots));

            await _guest.LeaveActiveRoomAsync(Token);
            await _host.LeaveActiveRoomAsync(Token);
            await _guest.RefreshReadinessMapsAsync("", Array.Empty<GameMapInfo>());
        }
        finally
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (dir.Exists) dir.Delete(true);
                    break;
                }
                catch (IOException) when (attempt < 20)
                {
                    await Task.Delay(25);
                }
            }
        }
    }

    [TestMethod]
    public async Task R2AcceptsExactDirectCreditsAndUnitLocksButRejectsLegacyDropdownsAndUnforcedOutOfRangeSnapshotsBeforeReady()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "r2-direct-locks-" + Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Resources"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "INI", "Game Options"));
            Directory.CreateDirectory(Path.Combine(dir.FullName, "Maps", "Battle"));
            File.WriteAllText(Path.Combine(dir.FullName, "ruleslc.ini"), "[General]");
            File.WriteAllText(Path.Combine(dir.FullName, "INI", "Game Options", "NavalCombat.ini"), "[GAYARD]\r\nTechLevel=11\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "Resources", "GameOptions.ini"),
                "[cmbCredits]\r\nItems=1000000,10000,20000\r\n[cmbStartingUnits]\r\nItems=20,0,1\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Battle\LegacyDropdown
2=Maps\Battle\DirectLock
3=Maps\Battle\PlainArena
[LegacyMode]
ForcedOptions=LegacyForced
[LegacyForced]
cmbCredits=0
cmbStartingUnits=0
[Maps\Battle\LegacyDropdown]
GameModes=LegacyMode
[Maps\Battle\DirectLock]
GameModes=标准对决-传统
Credits=5000
UnitCount=0
[Maps\Battle\PlainArena]
GameModes=标准对决-传统");
            const string starts = "[Header]\r\nWaypoint1=20,30\r\nWaypoint2=60,90\r\n";
            File.WriteAllText(Path.Combine(dir.FullName, "Maps", "Battle", "LegacyDropdown.map"), starts + "[Basic]\r\nName=LegacyDropdown\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "Maps", "Battle", "DirectLock.map"), starts + "[Basic]\r\nName=DirectLock\r\n");
            File.WriteAllText(Path.Combine(dir.FullName, "Maps", "Battle", "PlainArena.map"), starts + "[Basic]\r\nName=PlainArena\r\n");

            var maps = new MapCatalogService().LoadSkirmishMaps(dir.FullName);
            var legacyMap = maps.Single(m => m.Id == "LegacyDropdown");
            var directMap = maps.Single(m => m.Id == "DirectLock");
            var plainMap = maps.Single(m => m.Id == "PlainArena");
            string Sha1Of(GameMapInfo m) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(File.ReadAllBytes(m.FilePath))).ToLowerInvariant();

            await _guest.LeaveActiveRoomAsync(Token);
            await _host.LeaveActiveRoomAsync(Token);
            await ReadNotice("GAME");
            _guest.IsLightCone = _host.IsLightCone = true;
            var refresh = _guest.RefreshTunnelsAsync(ct: Token);
            var packet = await _relay.ReceiveAsync(Token);
            await _relay.SendAsync(packet.Buffer.AsMemory(0, 12), packet.RemoteEndPoint, Token);
            await refresh;
            var tunnel = _guest.Tunnels.Single();

            // 1. Legacy CY dropdown values 1000000 credits / 20 units (docs/0.4.0-xna.md:61) must be rejected by R2 rooms,
            //    BOTH when passed as effective 1000000/20 AND when disguised as raw 10000/0 with LegacyMode's RuleHash!
            _host.LocalMap = legacyMap;
            var legacyOpts = legacyMap.ApplyForcedOptions(new GameMatchOptions { GameMode = "LegacyMode", NavalCombat = true }, network: true);
            Assert.AreEqual(1000000, legacyOpts.Credits);
            Assert.AreEqual(20, legacyOpts.UnitCount);
            string legacyHash = MatchRuleFiles.Load(dir.FullName, legacyMap, legacyOpts with { RuleHash = "" }, network: true).Hash;
            legacyOpts.RuleHash = legacyHash;
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                _host.CreateRoomAsync("LegacyRejected", 2, null, tunnel, legacyMap.DisplayName, Sha1Of(legacyMap), legacyOpts, Token));

            var disguisedLegacyOpts = new GameMatchOptions
            {
                GameMode = "LegacyMode",
                Credits = 10000,
                UnitCount = 0,
                NavalCombat = true,
                RuleHash = legacyHash
            };
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
                _host.CreateRoomAsync("DisguisedLegacyRejected", 2, null, tunnel, legacyMap.DisplayName, Sha1Of(legacyMap), disguisedLegacyOpts, Token));
            Assert.ThrowsException<InvalidOperationException>(() =>
                MatchRuleFiles.Load(dir.FullName, legacyMap, disguisedLegacyOpts, network: true));

            // 2. Direct lock Credits=5000 / UnitCount=0 is accepted on host, preserved across guest initial sync (before VerifiedMap exists),
            //    and passes RoomReadinessProbe + ToggleReadyAsync once verified against DirectLock.
            using var guestOut = new StreamReader(_receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            await _guest.RefreshReadinessMapsAsync(dir.FullName, maps);
            _host.LocalMap = directMap;
            var directOpts = directMap.ApplyForcedOptions(new GameMatchOptions { NavalCombat = true }, network: true);
            Assert.AreEqual(5000, directOpts.Credits);
            Assert.AreEqual(0, directOpts.UnitCount);
            directOpts.RuleHash = MatchRuleFiles.Load(dir.FullName, directMap, directOpts, network: true).Hash;

            await _host.CreateRoomAsync("Direct5000", 2, null, tunnel, directMap.DisplayName, Sha1Of(directMap), directOpts, Token);
            await ReadNotice("GAME");
            var chan = _host.ActiveRoom!.Room.ChannelName;
            await _guest.JoinRoomAsync(_host.ActiveRoom.Room, ct: Token);
            await _sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {chan} :@Alice Bob\r\n:server 366 Alice {chan} :End\r\n"), Token);
            var syncedDirect = await DeliverState(await ReadNotice("LCMP"));
            Assert.AreEqual(5000, syncedDirect.MatchOptions!.Credits);
            Assert.AreEqual(0, syncedDirect.MatchOptions.UnitCount);

            await _guest.ToggleReadyAsync();
            Assert.IsTrue(_guest.ActiveRoom!.IsReady);
            Assert.AreSame(directMap, _guest.ActiveRoom.VerifiedMap);
            await RelayGuestNotice(await ReadGuestNotice(guestOut, "LCREADY 1"));
            await _guest.ToggleReadyAsync();
            await RelayGuestNotice(await ReadGuestNotice(guestOut, "LCREADY 0"));

            // 3. Forged host snapshots sending UnitCount=11 or Credits=5000 on unforced PlainArena must fail guest probe (RuleMismatch)
            //    and reject ToggleReadyAsync / MatchRuleFiles.Load before Ready!
            string plainSha1 = Sha1Of(plainMap);
            string plainHash = MatchRuleFiles.Load(dir.FullName, plainMap, new GameMatchOptions { NavalCombat = true }, network: true).Hash;
            _host.LocalMap = plainMap;
            var validPlainOpts = new GameMatchOptions { NavalCombat = true, RuleHash = plainHash };
            await _host.BroadcastRoomStateAsync(_host.ActiveRoom.Slots, plainMap.DisplayName, validPlainOpts, plainSha1);
            string validPlainWire = await ReadNotice("LCMP");
            await DeliverState(validPlainWire);

            foreach (var (badCredits, badUnits, rev) in new[] { (10000, 11, 10), (5000, 0, 11) })
            {
                var forged = DecodeState(validPlainWire);
                forged.Revision = rev;
                forged.Rules!.Credits = badCredits;
                forged.Rules.UnitCount = badUnits;
                string forgedB64 = Convert.ToBase64String(MessagePackSerializer.Serialize(
                    forged, MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray)));
                string forgedLine = $"NOTICE {chan} :\u0001LCMP {forgedB64}\u0001";

                var afterForged = await DeliverState(forgedLine);
                var mismatchLine = await ReadGuestNotice(guestOut, "LCREADY");
                StringAssert.EndsWith(mismatchLine, "\u0001");
                StringAssert.Contains(mismatchLine, $"LCREADY 0 {rev} 0 3");
                Assert.AreEqual(RoomReadyBlocker.RuleMismatch,
                    _guest.ActiveRoom.Slots.Single(s => s.IsLocalPlayer).ReadyBlocker);
                await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());
                Assert.ThrowsException<InvalidOperationException>(() =>
                    MatchRuleFiles.Load(dir.FullName, plainMap, afterForged.MatchOptions!, network: true));
            }

            // Also verify guest rejects a forged wire packet for LegacyDropdown carrying raw Credits=10000/UnitCount=0 + legacyHash before Ready!
            var forgedLegacy = DecodeState(validPlainWire);
            forgedLegacy.Revision = 12;
            forgedLegacy.Map = legacyMap.DisplayName;
            forgedLegacy.MapSha1 = Convert.FromHexString(Sha1Of(legacyMap));
            forgedLegacy.Mode = "LegacyMode";
            forgedLegacy.Rules!.Credits = 10000;
            forgedLegacy.Rules.UnitCount = 0;
            forgedLegacy.Rules.RuleHash = Convert.FromHexString(legacyHash);
            string forgedLegacyB64 = Convert.ToBase64String(MessagePackSerializer.Serialize(
                forgedLegacy, MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4BlockArray)));
            await DeliverState($"NOTICE {chan} :\u0001LCMP {forgedLegacyB64}\u0001");
            var legacyMismatch = await ReadGuestNotice(guestOut, "LCREADY");
            StringAssert.Contains(legacyMismatch, "LCREADY 0 12 0 3");
            Assert.AreEqual(RoomReadyBlocker.RuleMismatch,
                _guest.ActiveRoom.Slots.Single(s => s.IsLocalPlayer).ReadyBlocker);
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => _guest.ToggleReadyAsync());

            await _guest.LeaveActiveRoomAsync(Token);
            await _host.LeaveActiveRoomAsync(Token);
            await _guest.RefreshReadinessMapsAsync("", Array.Empty<GameMapInfo>());
        }
        finally
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (dir.Exists) dir.Delete(true);
                    break;
                }
                catch (IOException) when (attempt < 20)
                {
                    await Task.Delay(25);
                }
            }
        }
    }
}
