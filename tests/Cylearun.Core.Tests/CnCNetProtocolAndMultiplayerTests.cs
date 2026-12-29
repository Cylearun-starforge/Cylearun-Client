using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static Cylearun.Core.Net.CnCNet.CnCNetProtocol;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class CnCNetProtocolAndMultiplayerTests
{
    [TestMethod]
    public void Sha1Vectors_UseAsciiLowerHexAndLittleEndian()
    {
        Assert.AreEqual("a9993e3647", DeriveDefaultChannelKey("abc"));
        Assert.AreEqual(0x363e99a9u, CalculateV3PlayerId("AbC"));
        Assert.AreEqual(CalculateV3PlayerId("joe"), CalculateV3PlayerId("JOE"));
        var channel = GenerateGameChannelName(new Random(17));
        Assert.IsTrue(IsValidGameRoomChannelName(channel));
        Assert.IsFalse(IsValidGameRoomChannelName("#rooms,#other"));
        Assert.IsFalse(IsValidGameRoomChannelName("#rooms key"));
    }

    [DataTestMethod]
    [DataRow("用户名test", null, "test")]
    [DataRow("A_B-[4]{}^|", null, "A_B-[4]{}^|")]
    [DataRow("123abc", null, "CY_123abc")]
    [DataRow("Commander", "My Nick!", "MyNick")]
    [DataRow("-12345678901234567890", " ", "CY_-12345678901")]
    public void NicknameFiltersInvalidCharacters(string display, string? preferred, string expected) =>
        Assert.AreEqual(expected, SanitizeIrcNickname(display, preferred));

    [TestMethod]
    public void NicknameFallbackIsStable()
    {
        string nick = SanitizeIrcNickname("用户名");
        Assert.AreEqual(11, nick.Length);
        StringAssert.StartsWith(nick, "CY_");
        Assert.AreEqual(nick, SanitizeIrcNickname("用户名"));
    }

    [DataTestMethod]
    [DataRow(false, false, false, false)]
    [DataRow(true, true, false, false)]
    [DataRow(false, false, true, false)]
    [DataRow(false, false, false, true)]
    public void GameRoundTrip(bool locked, bool password, bool dynamicTunnel, bool closed)
    {
        var tunnels = new[]
        {
            new CnCNetTunnelInfo { Address = "a", Port = 80, Version = 2, PingMs = 1, Name = "V2" },
            new CnCNetTunnelInfo { Address = "b", Port = 81, Version = 3, PingMs = -1 },
            new CnCNetTunnelInfo { Address = "c", Port = 82, Version = 3, PingMs = 25, Name = "Fast" },
            new CnCNetTunnelInfo { Address = "d", Port = 83, Version = 3, PingMs = 150 }
        }.ToDictionary(t => t.EndpointKey);
        var names = new[] { "Alice", "Bob" };
        var line = BuildCtcpGame("8.37", 6, "#game123", "A;B", locked, password, closed, names,
            "Map;1", "Mode;2", dynamicTunnel ? "[DYN]" : "a:80", 2, "abcdef", "opts", 1, true, true);
        Assert.AreEqual(15, line.Split(';').Length);
        Assert.IsTrue(TryParseCtcpGame("Alice", line, tunnels, out var room, out var isClosed));
        Assert.IsNotNull(room);
        Assert.AreEqual("A B", room.RoomName);
        Assert.AreEqual("Map 1", room.MapName);
        Assert.AreEqual("Mode 2", room.GameMode);
        Assert.AreEqual("Alice", room.HostName);
        Assert.AreEqual("2/6", room.PlayersSummary);
        CollectionAssert.AreEqual(names, room.PlayerNames.ToArray());
        Assert.AreEqual(locked, room.IsLocked);
        Assert.AreEqual(password, room.HasPassword);
        Assert.AreEqual(closed, isClosed);
        Assert.AreEqual(dynamicTunnel, room.IsDynamicTunnel);
        Assert.AreEqual(dynamicTunnel ? "Fast" : "V2", room.TunnelName);
        Assert.AreEqual(dynamicTunnel ? "25ms" : "1ms", room.PingDisplay);
        Assert.IsTrue(room.IsLoadedGame && room.IsLadder);
        Assert.AreEqual(2, room.SkillLevel);
        Assert.AreEqual("abcdef", room.MapSha1);
        Assert.AreEqual(1, room.Difficulty);
        Assert.IsTrue(TryParseCtcpGame("Alice", line, null, out room, out _));
        Assert.AreEqual("--", room!.PingDisplay);
        Assert.IsFalse(TryParseCtcpGame("Alice", line.Replace("GAME B", "GAME A"), null, out _, out _));
        Assert.IsFalse(TryParseCtcpGame("Alice", line + ";", null, out _, out _));
    }

    [TestMethod]
    public void MasterListFiltersPrivateMalformedAndUnsupportedRows()
    {
        const string raw = "address;country;countrycode;name;password;clients;maxclients;official;latitude;longitude;version;distance\n" +
            "51.75.126.186:50001;France;FR;[EU]Hottwire.me;0;17;100;2;0;0;3;0\n" +
            "51.75.126.186:50000;France;FR;[EU]Hottwire.me;0;14;100;2;0;0;2;0\n" +
            "; comment\nx:1;X;XX;Private;1;1;2;0\nx:70000;X;XX;Bad;0;1;2;0\n" +
            ":80;X;XX;Bad;0;1;2;0\nx:1;X;XX;MM;0;1;2;0;0;0;4;0";
        var list = CnCNetTunnelService.ParseMasterList(raw);
        Assert.AreEqual(2, list.Count);
        Assert.AreEqual(3, list[0].Version);
        Assert.IsTrue(list[0].Official);
        Assert.AreEqual(17, list[0].Clients);
        Assert.AreEqual("51.75.126.186:50001", list[0].EndpointKey);
        Assert.AreEqual(2, list[1].Version);
        Assert.AreEqual("[FR] [EU]Hottwire.me (--) [v2]", list[1].DisplayText);
    }

    [TestMethod]
    public void NetworkSpawn_SeparatesLocalOrderingFromHouseOrdering()
    {
        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Bot, ColorIndex = 0, FactionId = "fue", Team = PlayerTeam.B, SpawnLocation = 5 },
            new PlayerSlot { State = SlotState.Human, Username = "Peer", ColorIndex = 2, SpawnLocation = 3,
                Team = PlayerTeam.B, RemoteIp = " ", RemotePort = 2345, FactionId = "observer" },
            new PlayerSlot { State = SlotState.Human, Username = "Me", FactionId = "soviet", ColorIndex = 6, SpawnLocation = 4, IsLocalPlayer = true }
        };
        var config = new NetworkMatchSessionConfig { LocalPlayerName = "Peer", TunnelIp = "127.0.0.1", TunnelPort = 5555,
            LocalPort = 1234, GameId = 445, IsHost = true, MaxAhead = 12, FrameSendRate = 6, Protocol = 1 };
        var ini = SpawnIniBuilder.BuildMatchIni(slots, new(), null, randomSeed: 313, networkSession: config);
        foreach (var entry in new[] { "IsSinglePlayer=No", "PlayerCount=2", "GameID=445", "Port=1234", "Host=Yes",
            "Seed=313", "FrameSendRate=6", "Protocol=1", "MaxAhead=12", "Name=Me", "Color=6" })
        {
            var pair = entry.Split('=');
            Assert.AreEqual(pair[1], ini.GetValue("Settings", pair[0]), pair[0]);
        }
        Assert.AreEqual("127.0.0.1", ini.GetValue("Tunnel", "Ip"));
        Assert.AreEqual("5555", ini.GetValue("Tunnel", "Port"));
        Assert.AreEqual("Peer", ini.GetValue("Other1", "Name"));
        Assert.AreEqual("0.0.0.0", ini.GetValue("Other1", "Ip"));
        Assert.AreEqual("2345", ini.GetValue("Other1", "Port"));
        Assert.IsTrue(ini.GetBool("Other1", "IsSpectator"));
        // Cylearun Resources/GameOptions.ini, [General] SpectatorInternalSideIndex.
        Assert.AreEqual("14", ini.GetValue("Other1", "Side"));
        Assert.IsTrue(ini.GetBool("IsSpectator", "Multi1"));
        Assert.AreEqual("90", ini.GetValue("SpawnLocations", "Multi1"));
        Assert.AreEqual("3", ini.GetValue("SpawnLocations", "Multi2"));
        Assert.AreEqual("4", ini.GetValue("SpawnLocations", "Multi3"));
        Assert.AreEqual("7", ini.GetValue("HouseCountries", "Multi3"));
        Assert.AreEqual("0", ini.GetValue("HouseColors", "Multi3"));
        Assert.AreEqual("2", ini.GetValue("Multi1_Alliances", "HouseAllyOne"));
        Assert.AreEqual("0", ini.GetValue("Multi3_Alliances", "HouseAllyOne"));
        slots[2].IsLocalPlayer = false;
        var other = SpawnIniBuilder.BuildMatchIni(slots, new(), null, randomSeed: 313,
            networkSession: new() { LocalPlayerName = "pEeR" });
        Assert.AreEqual("Peer", other.GetValue("Settings", "Name"));
        Assert.AreEqual("3", ini.GetValue("Settings", "Side"));
        Assert.AreEqual("3", other.GetValue("Other1", "Side"));
        Assert.IsFalse(other.ContainsSection("Tunnel"));
        Assert.IsFalse(other.GetSection("Settings")!.ContainsKey("MaxAhead"));
    }

    [TestMethod]
    public void ParsesRecordedLiveYurisRevengeGameBroadcastWithoutRoundTripHelper()
    {
        const string recordedWire =
            "GAME B;8.37;8;#cncnet-yr-game9182736;ARKK (#.REDZONE 3vs3 - [$-SELL FOR CASH-$]);" +
            "01000;HostAlpha,BuddyBeta;[8] Winter Wind;Standard;45.76.102.31:50001;0;2;" +
            "0123456789abcdef0123456789abcdef01234567;1,2,3;0";

        var tunnels = new Dictionary<string, CnCNetTunnelInfo>
        {
            ["45.76.102.31:50001"] = new CnCNetTunnelInfo
            {
                Address = "45.76.102.31",
                Port = 50001,
                Name = "CnCNet Japan",
                CountryCode = "JP",
                Version = 3,
                PingMs = 113
            }
        };

        Assert.IsTrue(TryParseCtcpGame("HostAlpha", recordedWire, tunnels, out var room, out var isClosed));
        Assert.IsNotNull(room);
        Assert.IsFalse(isClosed);
        Assert.AreEqual("#cncnet-yr-game9182736", room.ChannelName);
        Assert.AreEqual("ARKK (#.REDZONE 3vs3 - [$-SELL FOR CASH-$])", room.RoomName);
        Assert.AreEqual("HostAlpha", room.HostName);
        Assert.AreEqual("[8] Winter Wind", room.MapName);
        Assert.AreEqual("Standard", room.GameMode);
        Assert.AreEqual(2, room.CurrentPlayers);
        Assert.AreEqual(8, room.MaxPlayers);
        Assert.AreEqual("2/8", room.PlayersSummary);
        Assert.IsFalse(room.IsLocked);
        Assert.IsTrue(room.HasPassword);
        Assert.AreEqual("CnCNet Japan", room.TunnelName);
        Assert.AreEqual("113ms", room.PingDisplay);
        CollectionAssert.AreEqual(new[] { "HostAlpha", "BuddyBeta" }, room.PlayerNames.ToArray());
    }

    [TestMethod]
    public async Task ConnectJoinsOfficialYrChatWithPublicKeyWhenDiagnosticEnabled()
    {
        using var timeout = new CancellationTokenSource(8000);
        var ct = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var http = new HttpClient(new TunnelHandler
            {
                List = "127.0.0.1:50001;Test;CN;Local;0;0;8;1;0;0;3;0"
            });
            using var irc = new CnCNetIrcClient(new[] { ("127.0.0.1", new[] { port }) }, burstCapacity: 6, refillIntervalMs: 10);
            using var lobby = new CnCNetLobbyCoordinator(irc, new CnCNetTunnelService(http), initialAdvertiseDelayMs: 50);

            var connectTask = lobby.ConnectAsync("用户名test", null, null, includeOfficialYrChannels: true, ct: ct);
            using var server = await listener.AcceptTcpClientAsync(ct);
            using var input = new StreamReader(server.GetStream(), Encoding.UTF8, false);
            using var output = new StreamWriter(server.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };

            await input.ReadLineAsync().WaitAsync(ct); // USER
            await input.ReadLineAsync().WaitAsync(ct); // NICK
            await output.WriteLineAsync(":server 001 test :Welcome");

            var joins = new List<string>();
            for (int i = 0; i < 4; i++)
            {
                var line = (await input.ReadLineAsync().WaitAsync(ct))!;
                joins.Add(line);
            }

            await connectTask;
            CollectionAssert.AreEqual(
                new[]
                {
                    "JOIN #cylearun",
                    "JOIN #cylearun-games",
                    "JOIN #cncnet-yr ra1-derp",
                    "JOIN #cncnet-yr-games"
                },
                joins);
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task BridgeFramesBothDirectionsAndRejectsUnrelatedTraffic()
    {
        using var timeout = new CancellationTokenSource(5000);
        var ct = timeout.Token;
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var game = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        const uint me = 0x12345678, peer = 0x87654321;
        using var bridge = new V3LocalTunnelBridge(me, (IPEndPoint)server.Client.LocalEndPoint!,
            new[] { (peer, (ushort)0x1234) });
        bridge.Start();
        Assert.IsTrue(bridge.IsRunning);
        var registration = await server.ReceiveAsync(ct);
        // Rowtag v4.2.x registers the sender when the target is zero.
        CollectionAssert.AreEqual(new byte[] { 0x78, 0x56, 0x34, 0x12, 0, 0, 0, 0 }, registration.Buffer);
        var local = new IPEndPoint(IPAddress.Loopback, bridge.LocalBridgePort);
        await game.SendAsync(new byte[4], local, ct);
        byte[] packet = { 0, 1, 0x12, 0x34, 7, 9 };
        await game.SendAsync(packet, local, ct);
        var frame = await server.ReceiveAsync(ct);
        Assert.AreEqual(me, BinaryPrimitives.ReadUInt32LittleEndian(frame.Buffer));
        Assert.AreEqual(peer, BinaryPrimitives.ReadUInt32LittleEndian(frame.Buffer.AsSpan(4)));
        CollectionAssert.AreEqual(packet, frame.Buffer[8..]);
        var response = new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 0x12, 0x34, 0, 1, 40 };
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(4), me);
        await server.SendAsync(response, frame.RemoteEndPoint, ct);
        BinaryPrimitives.WriteUInt32LittleEndian(response, peer);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(4), peer);
        response[12] = 41;
        await server.SendAsync(response, frame.RemoteEndPoint, ct);
        BinaryPrimitives.WriteUInt32LittleEndian(response.AsSpan(4), me);
        await server.SendAsync(response.AsMemory(0, 11), frame.RemoteEndPoint, ct);
        response[12] = 42;
        await server.SendAsync(response, frame.RemoteEndPoint, ct);
        CollectionAssert.AreEqual(new byte[] { 0x12, 0x34, 0, 1, 42 }, (await game.ReceiveAsync(ct)).Buffer);
        bridge.Stop();
        Assert.IsFalse(bridge.IsRunning);
    }

    [TestMethod]
    public async Task IrcRegistrationPingNamesAndGameNoticesOverLoopback()
    {
        using var timeout = new CancellationTokenSource(8000);
        var ct = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            using var irc = new CnCNetIrcClient(new[] { ("127.0.0.1", new[] { ((IPEndPoint)listener.LocalEndpoint).Port }) }, burstCapacity: 6, refillIntervalMs: 10);
            using var lobby = new CnCNetLobbyCoordinator(irc);
            var names = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var opened = new TaskCompletionSource<MultiplayerRoomInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lobby.UsersUpdated += (_, n) => names.TrySetResult(n);
            lobby.RoomsUpdated += rooms =>
            {
                if (rooms.Count == 1) opened.TrySetResult(rooms[0]);
                else closed.TrySetResult(true);
            };
            var connect = irc.ConnectAsync("Alice", "8.37", ct);
            using var server = await listener.AcceptTcpClientAsync(ct);
            using var input = new StreamReader(server.GetStream(), Encoding.UTF8, false);
            using var output = new StreamWriter(server.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
            StringAssert.Matches((await input.ReadLineAsync().WaitAsync(ct))!, new(@"^USER yr\.[0-9a-f]{9} 0 \* :8\.37 yr CnCNet$"));
            Assert.AreEqual("NICK Alice", await input.ReadLineAsync().WaitAsync(ct));
            await output.WriteLineAsync(":server 433 * Alice :In use");
            string retry = (await input.ReadLineAsync().WaitAsync(ct))!;
            StringAssert.StartsWith(retry, "NICK Alice");
            Assert.AreNotEqual("NICK Alice", retry);
            await output.WriteLineAsync($":server 001 {retry[5..]} :Welcome");
            await connect;
            await output.WriteLineAsync("PING :token");
            Assert.AreEqual("PONG :token", await input.ReadLineAsync().WaitAsync(ct));
            await output.WriteLineAsync(":server 353 me = #lobby :@Alice +Bob");
            await output.WriteLineAsync(":server 353 me = #lobby :Carl");
            await output.WriteLineAsync(":server 366 me #lobby :End");
            CollectionAssert.AreEqual(new[] { "Alice", "Bob", "Carl" }, (await names.Task.WaitAsync(ct)).ToArray());
            string line = BuildCtcpGame("8.37", 4, "#game123", "测试", false, false, false, new[] { "Bob" }, "Map", "Mode", "[DYN]");
            await output.WriteLineAsync($":Bob!user@host NOTICE {YrGamesChannel} :\u0001{line}\u0001");
            Assert.AreEqual("测试", (await opened.Task.WaitAsync(ct)).RoomName);
            await output.WriteLineAsync($":Bob!user@host PRIVMSG {YrGamesChannel} :\u0001{line.Replace(";00000;", ";00100;")}\u0001");
            Assert.IsTrue(await closed.Task.WaitAsync(ct));
            await irc.DisconnectAsync();
            Assert.IsFalse(irc.IsConnected);
        }
        finally { listener.Stop(); }
    }

    private sealed class TunnelHandler : HttpMessageHandler
    {
        public string List { get; init; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsoluteUri == MasterTunnelListUrl)
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent(List) });
            Assert.AreEqual("/request?clients=2", request.RequestUri.PathAndQuery);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("[101, 202]") });
        }
    }

    [DataTestMethod]
    [DataRow(2, false, false)]
    [DataRow(3, false, false)]
    [DataRow(2, true, false)]
    [DataRow(3, true, false)]
    [DataRow(2, false, true)]
    [DataRow(3, false, true)]
    [DataRow(2, true, true)]
    [DataRow(3, true, true)]
    public async Task HostAndGuestReceiveMatchingLaunchSettings(int version, bool lightCone, bool fullOptions)
    {
        using var timeout = new CancellationTokenSource(15000);
        var ct = timeout.Token;
        using var tunnel = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)tunnel.Client.LocalEndPoint!;
        using var http = new HttpClient(new TunnelHandler { List = $"{endpoint};Test;XX;Local;0;0;8;1;0;0;{version};0" });
        var service = new CnCNetTunnelService(http);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var servers = new[] { ("127.0.0.1", new[] { ((IPEndPoint)listener.LocalEndpoint).Port }) };
            using var alice = new CnCNetIrcClient(servers, burstCapacity: 10, refillIntervalMs: 10);
            using var bob = new CnCNetIrcClient(servers, burstCapacity: 10, refillIntervalMs: 10);
            using var host = new CnCNetLobbyCoordinator(alice, service, initialAdvertiseDelayMs: 5000);
            using var guest = new CnCNetLobbyCoordinator(bob, service, initialAdvertiseDelayMs: 5000);
            host.IsLightCone = guest.IsLightCone = lightCone;
            async Task<TcpClient> Register(CnCNetIrcClient client, string nick)
            {
                var registration = client.ConnectAsync(nick, "8.37", ct);
                var socket = await listener.AcceptTcpClientAsync(ct);
                await socket.GetStream().WriteAsync(Encoding.ASCII.GetBytes($":server 001 {nick} :Welcome\r\n"), ct);
                await registration.WaitAsync(ct);
                return socket;
            }

            using var sender = await Register(alice, "Alice");
            using var receiver = await Register(bob, "Bob");
            using var input = new StreamReader(sender.GetStream());
            using var output = new StreamWriter(receiver.GetStream(), new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };
            var probe = guest.RefreshTunnelsAsync(ct: ct);
            var request = await tunnel.ReceiveAsync(ct);
            Assert.AreEqual(50, request.Buffer.Length);
            int idBytes = version == 3 ? 8 : 4;
            CollectionAssert.AreEqual(new byte[idBytes], request.Buffer[..idBytes]);
            await tunnel.SendAsync(request.Buffer.AsMemory(0, 12), request.RemoteEndPoint, ct);
            await probe;
            Assert.IsTrue(guest.Tunnels.Single().PingMs > 0);
            const string mapHash = "a9993e364706816aba3e25717850c26c9cd0d89d";
            var options = new GameMatchOptions { Credits = 14400, Superweapons = fullOptions, TechLevel = fullOptions ? 7 : 10 };
            if (fullOptions)
                await host.CreateRoomAsync("Test", 4, null, guest.Tunnels.Single(), "地图", mapHash, options, ct);
            else
                await host.CreateRoomAsync("Test", 4, null, guest.Tunnels.Single(), "地图", mapHash, "Mode", ct);
            var room = host.ActiveRoom!.Room;
            await guest.JoinRoomAsync(room, ct: ct);
            var slots = new[]
            {
                new PlayerSlot { State = SlotState.Human, Username = "Alice", ColorIndex = lightCone ? 0 : 4, SpawnLocation = 2 },
                new PlayerSlot { State = SlotState.Human, Username = "Bob", ColorIndex = lightCone ? 1 : 2,
                    FactionId = lightCone ? "observer" : "random", SpawnLocation = 7 },
                new PlayerSlot { State = SlotState.Bot, FactionId = lightCone ? "soviet" : "fue", ColorIndex = lightCone ? 2 : 1 }
            };
            if (fullOptions)
            {
                var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                guest.RoomStateChanged += s => { if (s?.MatchOptions != null) published.TrySetResult(); };
                await host.BroadcastRoomStateAsync(slots, "地图", options);
                while (await input.ReadLineAsync().WaitAsync(ct) is { } line)
                {
                    if (!line.StartsWith("NOTICE " + room.ChannelName + " ", StringComparison.Ordinal)) continue;
                    await output.WriteLineAsync(":Alice!user@host " + line);
                    break;
                }
                await published.Task.WaitAsync(ct);
            }
            await guest.ToggleReadyAsync();
            var acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            host.RoomStateChanged += snapshot =>
            {
                if (snapshot?.Slots.Any(s => s.Username == "Bob" && s.IsReady) == true) acknowledged.TrySetResult();
            };
            using var bobInput = new StreamReader(receiver.GetStream(), Encoding.UTF8, false, 1024, leaveOpen: true);
            string? notice;
            do { notice = await bobInput.ReadLineAsync().WaitAsync(ct); }
            while (notice != null && !notice.Contains("READY 1"));
            Assert.IsNotNull(notice);
            StringAssert.Contains(notice, (lightCone ? "\u0001LCREADY 1" : "\u0001READY 1") + (fullOptions ? " " : "\u0001"));
            await sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
                $":server 353 Alice = {room.ChannelName} :@Alice Bob\r\n:server 366 Alice {room.ChannelName} :End\r\n" +
                $":Bob!user@host {notice}\r\n"), ct);
            await acknowledged.Task.WaitAsync(ct);
            IniDocument? hostIni = null;
            NetworkMatchSessionConfig? guestConfig = null;
            var ready = new TaskCompletionSource<IniDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.MatchLaunchReady += (ini, _, _) => hostIni = ini;
            guest.MatchLaunchReady += (ini, config, _) => { guestConfig = config; ready.TrySetResult(ini); };
            guest.JoinError += error => ready.TrySetException(new InvalidOperationException(error));
            host.RawIrcTraffic += (outbound, line) =>
            {
                // Editing the next match while the launch snapshot is in flight must not change this one.
                if (outbound && line.Contains(lightCone ? "\u0001LCMP " : "\u0001CYMP ")) options.Credits = 20000;
            };
            await host.LaunchHostedMatchAsync(slots, options, new() { DisplayName = "地图" }, 567, ct);
            while (await input.ReadLineAsync().WaitAsync(ct) is string line)
            {
                if (!line.StartsWith("NOTICE " + room.ChannelName + " ", StringComparison.Ordinal)) continue;
                await output.WriteLineAsync(":Alice!user@host " + line);
                if (line.Contains("STARTV" + version)) break;
            }
            var guestIni = await ready.Task.WaitAsync(ct);
            Assert.IsFalse(guest.ActiveRoom!.IsReady, "A successful start consumes the local ready click.");
            Assert.IsNotNull(hostIni);
            Assert.AreEqual("Alice", hostIni.GetValue("Settings", "Name"));
            Assert.AreEqual("Bob", guestIni.GetValue("Settings", "Name"));
            Assert.AreEqual("No", guestIni.GetValue("Settings", "Host"));
            Assert.AreEqual("567", guestIni.GetValue("Settings", "Seed"));
            Assert.AreEqual("地图", guestIni.GetValue("Settings", "MapName"));
            Assert.AreEqual(20000, options.Credits);
            Assert.AreEqual("14400", hostIni.GetValue("Settings", "Credits"));
            Assert.AreEqual("14400", guestIni.GetValue("Settings", "Credits"));
            if (fullOptions)
            {
                Assert.IsTrue(guestIni.GetBool("Settings", "Superweapons"));
                Assert.AreEqual("7", guestIni.GetValue("Settings", "TechLevel"));
                Assert.AreEqual("7", hostIni.GetValue("Settings", "TechLevel"));
            }
            Assert.AreEqual(!lightCone, guestIni.GetSection("Settings")!.ContainsKey("SidebarHack"));
            Assert.AreEqual(hostIni.GetValue("Settings", "GameID"), guestIni.GetValue("Settings", "GameID"));
            Assert.AreEqual(hostIni.GetValue("Settings", "Side"), guestIni.GetValue("Other1", "Side"));
            Assert.AreEqual(lightCone ? "1" : "6", guestIni.GetValue("SpawnLocations", "Multi1"));
            // CY maps FUE to 7. LC maps Soviets to 2 and SpectatorInternalSideIndex to 0.
            Assert.AreEqual(lightCone ? "2" : "7", hostIni.GetValue("HouseCountries", "Multi3"));
            Assert.AreEqual(lightCone ? "2" : "7", guestIni.GetValue("HouseCountries", "Multi3"));
            if (lightCone)
            {
                Assert.AreEqual("0", hostIni.GetValue("Settings", "Color"));
                Assert.AreEqual("0", guestIni.GetValue("Other1", "Color"));
                Assert.AreEqual("1", guestIni.GetValue("Settings", "Color"));
                Assert.AreEqual("1", hostIni.GetValue("Other1", "Color"));
                Assert.AreEqual("2", hostIni.GetValue("HouseColors", "Multi3"));
                Assert.AreEqual("2", guestIni.GetValue("HouseColors", "Multi3"));
                Assert.AreEqual("0", guestIni.GetValue("Settings", "Side"));
                Assert.AreEqual("0", hostIni.GetValue("Other1", "Side"));
                Assert.IsTrue(guestIni.GetBool("Settings", "IsSpectator"));
            }
            Assert.AreEqual(version == 3 ? 2 : 202, guestIni.GetInt("Settings", "Port"));
            Assert.AreEqual(hostIni.GetInt("Other1", "Port"), guestIni.GetInt("Settings", "Port"));
            Assert.IsNotNull(guestConfig);
            if (fullOptions)
            {
                var first = guestConfig;
                using (guest.TakeMatchBridge(first)) { }
                await host.FinishHostedMatchAsync(first.GameId);
                do { notice = await bobInput.ReadLineAsync().WaitAsync(ct); }
                while (notice != null && !notice.Contains("READY 0 "));
                Assert.IsNotNull(notice);
                await sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes($":Bob!user@host {notice}\r\n"), ct);
                acknowledged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ready = new TaskCompletionSource<IniDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
                await guest.ToggleReadyAsync();
                do { notice = await bobInput.ReadLineAsync().WaitAsync(ct); }
                while (notice != null && !notice.Contains("READY 1 "));
                Assert.IsNotNull(notice);
                StringAssert.EndsWith(notice, $" {first.GameId} 0\u0001");
                await sender.GetStream().WriteAsync(Encoding.ASCII.GetBytes($":Bob!user@host {notice}\r\n"), ct);
                await acknowledged.Task.WaitAsync(ct);
                await host.LaunchHostedMatchAsync(host.ActiveRoom!.Slots, host.ActiveRoom.MatchOptions!,
                    new() { DisplayName = "地图" }, 123, ct);
                while (await input.ReadLineAsync().WaitAsync(ct) is { } line)
                {
                    if (!line.StartsWith("NOTICE " + room.ChannelName + " ", StringComparison.Ordinal)) continue;
                    await output.WriteLineAsync(":Alice!user@host " + line);
                    if (line.Contains("\u0001STARTV" + version)) break;
                }
                guestIni = await ready.Task.WaitAsync(ct);
                Assert.AreEqual("123", guestIni.GetValue("Settings", "Seed"));
                Assert.AreEqual("14400", guestIni.GetValue("Settings", "Credits"));
                Assert.AreNotEqual(first.GameId, guestConfig.GameId);
                Assert.IsFalse(guest.ActiveRoom.IsReady);
            }
            using var relay = guest.TakeMatchBridge(guestConfig);
            await guest.DisposeAsync();
            if (version == 2)
            {
                Assert.IsNull(relay);
                return;
            }
            // Leaving IRC while the engine is running must not tear down its local UDP relay.
            Assert.IsNotNull(relay);
            Assert.IsTrue(relay.IsRunning);
            using var engine = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            await engine.SendAsync(new byte[] { 0, 2, 0, 1, 42 }, new IPEndPoint(IPAddress.Loopback, guestConfig.TunnelPort), ct);
            UdpReceiveResult forwarded;
            do { forwarded = await tunnel.ReceiveAsync(ct); } while (forwarded.Buffer.Length == 8);
            CollectionAssert.AreEqual(new byte[] { 0, 2, 0, 1, 42 }, forwarded.Buffer[8..]);
        }
        finally { listener.Stop(); }
    }
}
