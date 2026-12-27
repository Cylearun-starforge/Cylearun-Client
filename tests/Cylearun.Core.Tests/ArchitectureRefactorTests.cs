using System.Net;
using System.Net.Sockets;
using System.Text;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cylearun.Core.Tests;

[TestClass]
public sealed class ArchitectureRefactorTests
{
    [TestMethod]
    public void UpdateRa2MdVideoSettings_WritesVideoAudioAndOptionsMatchingXnaClientConventions()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var ra = Path.Combine(dir.FullName, "ra2md.ini");
            var draw = Path.Combine(dir.FullName, "ddraw.ini");
            File.WriteAllText(ra, "[Video]\nScreenWidth=800\nKeep=1\n[Audio]\nKeep=2\n[Options]\nKeep=3\n");
            File.WriteAllText(draw, "[ddraw]\nwidth=800\nrenderer=gdi\n[Other]\nKeep=4\n");
            var settings = new LauncherSettings
            {
                ScreenWidth = 1600, ScreenHeight = 900, WindowedMode = true, StretchMovies = false,
                Renderer = "DDrawCompat"
            };
            YrGameLauncherService.UpdateRa2MdVideoSettings(dir.FullName, settings);
            var game = IniDocument.LoadFile(ra);
            var wrapper = IniDocument.LoadFile(draw);
            Assert.AreEqual("1600", game.GetValue("Video", "ScreenWidth"));
            Assert.AreEqual("900", game.GetValue("Video", "ScreenHeight"));
            Assert.AreEqual("no", game.GetValue("Video", "StretchMovies"));
            Assert.AreEqual("yes", game.GetValue("Video", "Video.Windowed"));
            Assert.AreEqual("yes", game.GetValue("Video", "NoWindowFrame"));
            Assert.AreEqual("yes", game.GetValue("Video", "VideoBackBuffer"));
            Assert.AreEqual("1", game.GetValue("Video", "Keep"));
            Assert.AreEqual("0.70", game.GetValue("Audio", "ScoreVolume"));
            Assert.AreEqual("0.80", game.GetValue("Audio", "SoundVolume"));
            Assert.AreEqual("0.80", game.GetValue("Audio", "VoiceVolume"));
            Assert.AreEqual("yes", game.GetValue("Audio", "IsScoreShuffle"));
            Assert.AreEqual("2", game.GetValue("Audio", "Keep"));
            Assert.AreEqual("DDrawCompat", game.GetValue("Options", "Renderer"));
            Assert.AreEqual("4", game.GetValue("Options", "ScrollRate"));
            Assert.AreEqual("yes", game.GetValue("Options", "UnitActionLines"));
            Assert.AreEqual("2", game.GetValue("Options", "DetailLevel"));
            Assert.AreEqual("3", game.GetValue("Options", "Keep"));
            Assert.AreEqual("1600", wrapper.GetValue("ddraw", "width"));
            Assert.AreEqual("900", wrapper.GetValue("ddraw", "height"));
            Assert.AreEqual("true", wrapper.GetValue("ddraw", "windowed"));
            Assert.AreEqual("false", wrapper.GetValue("ddraw", "border"));
            Assert.AreEqual("gdi", wrapper.GetValue("ddraw", "renderer"));
            Assert.AreEqual("4", wrapper.GetValue("Other", "Keep"));

            settings.MusicVolumePercent = -5;
            settings.SoundVolumePercent = 120;
            settings.ScrollRate = 9;
            settings.BorderlessWindowed = false;
            settings.BackBufferInVram = false;
            settings.UnitActionLines = false;
            YrGameLauncherService.UpdateRa2MdVideoSettings(dir.FullName, settings);
            game = IniDocument.LoadFile(ra);
            Assert.AreEqual("0.00", game.GetValue("Audio", "ScoreVolume"));
            Assert.AreEqual("1.00", game.GetValue("Audio", "SoundVolume"));
            Assert.AreEqual("1.00", game.GetValue("Audio", "VoiceVolume"));
            Assert.AreEqual("6", game.GetValue("Options", "ScrollRate"));
            Assert.AreEqual("no", game.GetValue("Options", "UnitActionLines"));
            Assert.AreEqual("no", game.GetValue("Video", "VideoBackBuffer"));
            Assert.AreEqual("no", game.GetValue("Video", "NoWindowFrame"));
            Assert.AreEqual("true", IniDocument.LoadFile(draw).GetValue("ddraw", "border"));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [TestMethod]
    public async Task OutboundQueue_CoalescesDuplicateKeys_AndPrioritizesUrgentPong()
    {
        using var timeout = new CancellationTokenSource(8000);
        var ct = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var irc = new CnCNetIrcClient(
                new[] { ("127.0.0.1", new[] { port }) },
                burstCapacity: 1,
                refillIntervalMs: 250);

            var connectTask = irc.ConnectAsync("Tester", "8.37", ct);
            using var server = await listener.AcceptTcpClientAsync(ct);
            using var input = new StreamReader(server.GetStream(), Encoding.UTF8, false);
            using var output = new StreamWriter(server.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };

            await input.ReadLineAsync().WaitAsync(ct); // USER
            await input.ReadLineAsync().WaitAsync(ct); // NICK
            await output.WriteLineAsync(":server 001 Tester :Welcome");
            await connectTask;

            var t1 = irc.SendQueuedAsync("NOTICE #cy-game1 :first", coalesceKey: "adv:#cy-game1", ct);
            var t2 = irc.SendQueuedAsync("NOTICE #cy-game1 :second", coalesceKey: "state:#cy-game1", ct);
            var t3 = irc.SendQueuedAsync("NOTICE #cy-game1 :third", coalesceKey: "state:#cy-game1", ct);
            var t4 = irc.SendQueuedAsync("NOTICE #cy-game1 :latest", coalesceKey: "state:#cy-game1", ct);

            // Urgent PING/PONG must bypass the token bucket immediately
            await output.WriteLineAsync("PING :urgent-check");
            var firstLine = await input.ReadLineAsync().WaitAsync(ct);
            var secondLine = await input.ReadLineAsync().WaitAsync(ct);
            var thirdLine = await input.ReadLineAsync().WaitAsync(ct);

            var received = new[] { firstLine, secondLine, thirdLine };
            Assert.IsTrue(received.Contains("PONG :urgent-check"), $"Expected urgent PONG, got: {string.Join(" | ", received)}");
            Assert.IsTrue(received.Contains("NOTICE #cy-game1 :first"), $"Expected first adv, got: {string.Join(" | ", received)}");
            Assert.IsTrue(received.Contains("NOTICE #cy-game1 :latest"), $"Expected coalesced latest state, got: {string.Join(" | ", received)}");

            await Task.WhenAll(t1, t2, t3, t4);
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task ConnectDefaultsToCylearunAndRoomDirectoryOnly()
    {
        using var timeout = new CancellationTokenSource(8000);
        var ct = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var http = new HttpClient(new StubTunnelHandler());
            using var irc = new CnCNetIrcClient(new[] { ("127.0.0.1", new[] { port }) }, burstCapacity: 6, refillIntervalMs: 10);
            using var lobby = new CnCNetLobbyCoordinator(irc, new CnCNetTunnelService(http), initialAdvertiseDelayMs: 50);

            var connectTask = lobby.ConnectAsync("指挥官", null, null, ct: ct);
            using var server = await listener.AcceptTcpClientAsync(ct);
            using var input = new StreamReader(server.GetStream(), Encoding.UTF8, false);
            using var output = new StreamWriter(server.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };

            await input.ReadLineAsync().WaitAsync(ct); // USER
            await input.ReadLineAsync().WaitAsync(ct); // NICK
            await output.WriteLineAsync(":server 001 CY_12345678 :Welcome");

            var join1 = await input.ReadLineAsync().WaitAsync(ct);
            var join2 = await input.ReadLineAsync().WaitAsync(ct);
            await connectTask;

            CollectionAssert.AreEqual(new[] { "JOIN #cylearun", "JOIN #cylearun-games" }, new[] { join1, join2 });
            Assert.AreEqual("#cylearun", lobby.ActiveLobbyChannel);
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public async Task FullEightSlotUnicodeRoomStateSyncsInSingleCympNotice()
    {
        using var timeout = new CancellationTokenSource(8000);
        var ct = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            using var ircHost = new CnCNetIrcClient(new[] { ("127.0.0.1", new[] { port }) }, burstCapacity: 10, refillIntervalMs: 10);
            using var ircGuest = new CnCNetIrcClient(new[] { ("127.0.0.1", new[] { port }) }, burstCapacity: 10, refillIntervalMs: 10);
            using var host = new CnCNetLobbyCoordinator(ircHost, initialAdvertiseDelayMs: 5000, stateDebounceMs: 0);
            using var guest = new CnCNetLobbyCoordinator(ircGuest, initialAdvertiseDelayMs: 5000, stateDebounceMs: 0);

            async Task<(TcpClient Socket, StreamReader In, StreamWriter Out)> AcceptAndWelcome(string nick, Task connectTask)
            {
                var sock = await listener.AcceptTcpClientAsync(ct);
                var sr = new StreamReader(sock.GetStream(), Encoding.UTF8, false);
                var sw = new StreamWriter(sock.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\r\n" };
                await sr.ReadLineAsync().WaitAsync(ct);
                await sr.ReadLineAsync().WaitAsync(ct);
                await sw.WriteLineAsync($":server 001 {nick} :Welcome");
                await connectTask;
                return (sock, sr, sw);
            }

            var hConn = ircHost.ConnectAsync("HostA", "8.37", ct);
            var (hSock, hIn, _) = await AcceptAndWelcome("HostA", hConn);
            var gConn = ircGuest.ConnectAsync("GuestB", "8.37", ct);
            var (gSock, _, gOut) = await AcceptAndWelcome("GuestB", gConn);
            using var _h = hSock;
            using var _g = gSock;

            await host.CreateRoomAsync("虚幻八人满房测试", 8, null, null, "冰天雪地", "abc", "标准对战(传统)", ct);
            var room = host.ActiveRoom!.Room;
            await guest.JoinRoomAsync(room, ct: ct);

            // Drain JOIN + MODE from host socket
            await hIn.ReadLineAsync().WaitAsync(ct);
            await hIn.ReadLineAsync().WaitAsync(ct);

            var synced = new TaskCompletionSource<CnCNetRoomSession>(TaskCreationOptions.RunContinuationsAsynchronously);
            guest.RoomStateChanged += s =>
            {
                if (s != null && s.Slots.Count == 8) synced.TrySetResult(s);
            };

            var slots = Enumerable.Range(0, 8).Select(i => new PlayerSlot
            {
                State = i < 2 ? SlotState.Human : SlotState.Bot,
                Username = i == 0 ? "HostA" : i == 1 ? "GuestB" : "",
                Clan = $"<星海舰队{i}>",
                Title = $"<先锋指挥官{i}>",
                FactionId = i % 2 == 0 ? "fue" : "ranger",
                ColorIndex = i,
                SpawnLocation = i + 1,
                Team = i < 4 ? PlayerTeam.A : PlayerTeam.B
            }).ToList();

            await host.BroadcastRoomStateAsync(slots, "冰天雪地", "标准对战(传统)");

            var cympLine = (await hIn.ReadLineAsync().WaitAsync(ct))!;
            StringAssert.Contains(cympLine, "\u0001CYMP ");
            Assert.IsTrue(Encoding.UTF8.GetByteCount(cympLine) < 510, $"CYMP exceeded IRC line limit: {cympLine.Length}");

            await gOut.WriteLineAsync(":HostA!user@host " + cympLine);
            var guestSession = await synced.Task.WaitAsync(ct);
            Assert.AreEqual(8, guestSession.Slots.Count);
            Assert.AreEqual("<星海舰队7>", guestSession.Slots[7].Clan);
            Assert.AreEqual("冰天雪地", guestSession.Room.MapName);
        }
        finally
        {
            listener.Stop();
        }
    }

    [TestMethod]
    public void SpawnMapPreprocessor_PromotesMultiplayerDialogSettingsToTop()
    {
        const string input =
            "[Header]\nWidth=100\n\n" +
            "[Basic]\nName=TestMap\n\n" +
            "[MultiplayerDialogSettings]\nMoney=15000\nBases=yes\n\n" +
            "[Waypoints]\n0=12345\n";

        var output = SpawnMapPreprocessor.PromoteMultiplayerDialogSettings(input);
        StringAssert.StartsWith(output.TrimStart(), "[MultiplayerDialogSettings]");
        StringAssert.Contains(output, "Money=15000");
        StringAssert.Contains(output, "[Basic]");
        StringAssert.Contains(output, "[Waypoints]");
    }

    [TestMethod]
    public void NewsFeedService_ParsesToml_AndFallsBackSilentlyOnFailure()
    {
        const string toml =
            "[[Slides]]\nTitle = \"测试标题\"\nSubtitle = \"副标题\"\nImageAsset = \"Home/info/A1.png\"\nBody = \"正文\"\n";
        var doc = NewsFeedService.ParseToml(toml);
        Assert.AreEqual(1, doc.Slides.Count);
        Assert.AreEqual("测试标题", doc.Slides[0].Title);

        var defaults = NewsFeedService.CreateDefaultSlides();
        Assert.IsTrue(defaults.Count >= 2);
    }

    [TestMethod]
    public async Task NewsFeedService_ReturnsNullSilentlyWhenUnreachable()
    {
        using var http = new HttpClient(new FailingHandler());
        var svc = new NewsFeedService(http);
        var result = await svc.FetchLatestAsync(new[] { "https://invalid.example.test/news.toml" });
        Assert.IsNull(result);
    }

    [DataTestMethod]
    [DataRow("ruleslc.ini", true)]
    [DataRow("rulescy.ini", false)]
    [DoNotParallelize]
    public void ExternalGameDirectoryIsAvailableOnlyInDiagnosticAndDeveloperBuilds(string rules, bool useEnvironment)
    {
        const string variable = "CYLEARUN_GAME_DIR";
        var original = Environment.GetEnvironmentVariable(variable);
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            var launcher = root.CreateSubdirectory("Client");
            var external = root.CreateSubdirectory("External").FullName;
            File.WriteAllText(Path.Combine(external, rules), "");
            Environment.SetEnvironmentVariable(variable, useEnvironment ? external : null);
            var service = new SettingsService(Path.Combine(launcher.FullName, "settings.toml"), launcher.FullName);
            if (!useEnvironment) File.WriteAllText(service.SettingsFilePath, $"GameDirectory = '{external}'");
#if DEBUG || DEVELOPER
            Assert.AreEqual(external, service.Load().GameDirectory);
            launcher.CreateSubdirectory("Game");
            Assert.AreEqual(external, service.Load().GameDirectory);
#else
            Assert.AreEqual("", service.Load().GameDirectory);
            File.WriteAllText(Path.Combine(launcher.FullName, rules), "");
            Assert.AreEqual(launcher.FullName, service.Load().GameDirectory);
            var bundled = launcher.CreateSubdirectory("Game");
            Assert.AreEqual(bundled.FullName, service.Load().GameDirectory);
#endif
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, original);
            root.Delete(true);
        }
    }

    [DataTestMethod]
    [DataRow("1.0")]
    [DataRow("1.0.0.4")]
    [DataRow("1.0.patch")]
    [DataRow("1.00.0")]
    [DataRow("1.0.0-dev.01")]
    [DataRow("1.0.0-dev..1")]
    [DataRow("1.0.0-")]
    [DataRow("1.0.0-非法")]
    [DataRow("1.0.0+")]
    [DataRow("1.0.0+bad..metadata")]
    [DataRow("vv1.0.0")]
    [DataRow(" 1.0.0")]
    public void InvalidVersionsNeverAuthorizeAnUpgrade(string invalid)
    {
        Assert.IsFalse(LauncherUpdateService.IsNewerVersion(invalid, "0.5.0"));
        Assert.IsFalse(LauncherUpdateService.IsNewerVersion("2.0.0", invalid));
    }

    [DataTestMethod]
    [DataRow("0.5.0-dev.1", "0.4.0", true)]
    [DataRow("0.5.0-dev.9", "0.5.0-dev.1", true)]
    [DataRow("0.5.0-dev.10", "0.5.0-dev.9", true)]
    [DataRow("0.5.0-dev.9", "0.5.0-dev.10", false)]
    [DataRow("0.5.0", "0.5.0-dev.10", true)]
    [DataRow("0.6.0-dev.1", "0.5.0", true)]
    [DataRow("0.5.0-dev-10", "0.5.0-dev-9", true)]
    [DataRow("0.5.0-dev.10000000000", "0.5.0-dev.9999999999", true)]
    [DataRow("0.5.0-1a", "0.5.0-9", true)]
    [DataRow("0.5.0-a", "0.5.0-Z", true)]
    [DataRow("0.5.0+build.2", "0.5.0+build.1", false)]
    [DataRow("v0.2.0", "0.1.0", true)]
    [DataRow("0.1.0", "0.1.0-preview.1", true)]
    [DataRow("v0.1.0-preview.2", "0.1.0-preview.1", true)]
    [DataRow("v0.1.0-preview.1", "0.1.0", false)]
    [DataRow("v0.1.0", "0.1.0", false)]
    public void LauncherUpdateService_ComparesSemVerCorrectly(string candidate, string current, bool expectedNewer) =>
        Assert.AreEqual(expectedNewer, LauncherUpdateService.IsNewerVersion(candidate, current));

    [TestMethod]
    public void MatchHistoryService_PersistsNewestFirstAndCapsAt100()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "CyRecordsTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var path = Path.Combine(tempDir, "records.toml");
            var svc = new MatchHistoryService(path);
            for (int i = 0; i < 105; i++)
            {
                svc.Add(new MatchRecordEntry
                {
                    MapName = $"Map{i}",
                    FactionName = "F.U.E",
                    Mode = "遭遇战",
                    Result = "已启动",
                    Duration = "--",
                    TimestampIso = $"2026-12-23T00:{i % 60:D2}:00"
                });
            }

            var loaded = new MatchHistoryService(path).Load();
            Assert.AreEqual(100, loaded.Count);
            Assert.AreEqual("Map104", loaded[0].MapName);
            Assert.AreEqual("Map5", loaded[^1].MapName);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    private sealed class StubTunnelHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent("127.0.0.1:50001;Test;CN;Local;0;0;8;1;0;0;3;0")
            });
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Simulated unreachable mirror");
    }
}
