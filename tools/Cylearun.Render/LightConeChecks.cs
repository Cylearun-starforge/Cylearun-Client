using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Cylearun.Core.Models;
using Cylearun.Core.Net.CnCNet;
using Cylearun.Core.Services;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectLightConeFactions(string output)
    {
        var game = Directory.CreateDirectory(Path.Combine(output, "LightConeFixture")).FullName;
        File.WriteAllText(Path.Combine(game, "ruleslc.ini"), "[General]");
        Directory.CreateDirectory(Path.Combine(game, "INI"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Battle"));
        File.Copy(Path.Combine(System.AppContext.BaseDirectory, "Assets", "DefaultMaps", "围困之都.png"),
            Path.Combine(game, "Maps", "Battle", "围困之都.png"), overwrite: true);
        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"),
            "[MultiMaps]\n1=Maps\\Battle\\围困之都\n[Maps\\Battle\\围困之都]\nGameModes=标准对决-传统");
        File.WriteAllText(Path.Combine(game, "Maps", "Battle", "围困之都.map"),
            "[Basic]\nMultiplayerOnly=1\n[Header]\nNumberStartingPoints=4\nWaypoint1=15,25\nWaypoint2=35,45\nWaypoint3=55,65\nWaypoint4=75,85");
        var saved = new SettingsService(Path.Combine(output, "rules-fixture.toml"), game);
        var vm = new MainViewModel(offline: true, settingsService: saved);
        try
        {
            vm.Settings.GameDirectory = game;
            vm.OptGameMode = "极速经济[高矿]";
            vm.QuickMatchMode = new("极速经济[高矿]", "极速经济[高矿]");
            vm.RefreshMaps();
            File.WriteAllText(Path.Combine(output, "LightConeDefaults.txt"),
                $"{vm.OptFps},{vm.OptCredits},{vm.OptHideLocation}");
            File.WriteAllLines(Path.Combine(output, "LightConeModes.txt"), new[]
            {
                string.Join(",", vm.GameModeOptions), vm.OptGameMode,
                string.Join(",", vm.QuickMatchModeOptions.Select(m => m.Value)), vm.QuickMatchMode.Value
            });
            vm.CampaignSubPage = CampaignSubPage.Archives;
            File.WriteAllText(Path.Combine(output, "LightConeCampaign.txt"), vm.ArchiveSummary);
            vm.CampaignSubPage = CampaignSubPage.Hub;
            var host = vm.SkirmishSlots[0];
            var skirmish = new SkirmishView { DataContext = vm };
            Arrange(skirmish);
            File.WriteAllLines(Path.Combine(output, "TerrainCover.txt"),
                VisibleParts(skirmish).OfType<TextBlock>().Select(t => t.Text));
            if (System.Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                Capture(skirmish, Path.Combine(output, "LightConeRules.png"));
            var checks = VisibleParts(skirmish).OfType<CheckBox>().Where(c => c.IsEnabled).ToArray();
            foreach (var box in checks)
                if (box.Content is "多位工程师" or "超级武器" or "基地车重新部署")
                    box.IsChecked = !box.IsChecked;
            File.WriteAllLines(Path.Combine(output, "LocalRules.txt"), new[]
            {
                $"{vm.MatchOptions.MultiEngineer},{vm.MatchOptions.Superweapons},{vm.MatchOptions.McvRedeploy}",
                string.Join(",", vm.UnitOptions)
            });
            vm.OptUnitCount = 7;
            vm.OptBattleTime = "18:00";
            vm.SaveRulesCommand.Execute(null);
            var reloaded = new MainViewModel(offline: true, settingsService: saved);
            try
            {
                reloaded.LoadRulesCommand.Execute(null);
                var restored = reloaded.MatchOptions;
                File.WriteAllText(Path.Combine(output, "RestoredRules.txt"),
                    $"{restored.UnitCount},{restored.BattleTime},{restored.Superweapons},{restored.McvRedeploy},{restored.MultiEngineer}");
            }
            finally { reloaded.Shutdown(); }
            host.OpenSideSelectCommand.Execute(null);
            var selector = new FactionSelector { DataContext = vm };
            Arrange(selector);
            File.WriteAllLines(Path.Combine(output, "LightConeSelector.txt"),
                VisibleParts(selector).OfType<TextBlock>().Select(t => t.Text));
            if (System.Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                Capture(selector, Path.Combine(output, "LightConeSelector.png"));
            File.WriteAllLines(Path.Combine(output, "LightConeFactions.txt"), new[]
            {
                host.Model.FactionId, vm.PreviewFaction.Id,
                string.Join(",", vm.BygoneFactions.Concat(vm.FutureFactions).Select(f => f.NameZh))
            });
            vm.CommitRandomSideCommand.Execute(null);
            host.OpenSideSelectCommand.Execute(null);
            File.WriteAllText(Path.Combine(output, "LightConeRandom.txt"),
                string.Join(" ", vm.PreviewFaction.Traits.Select(t => t.Description)));
            vm.CommitSideCommand.Execute(null);
            vm.AddSkirmishSlotCommand.Execute(null);
            vm.OpenRaidCommand.Execute(vm.RaidMissions[0]);
            File.WriteAllLines(Path.Combine(output, "LightConeCycles.txt"), new[]
            {
                vm.RaidSlots[0].Model.FactionId, Cycle(host), Cycle(vm.SkirmishSlots.Last()), Cycle(vm.RaidSlots[1])
            });

            string Cycle(PlayerSlotViewModel slot) => string.Join(",", Enumerable.Range(0, 7).Select(_ =>
            {
                slot.CycleFactionCommand.Execute(null);
                return slot.FactionNameZh;
            }));
            vm.CloseRaidRoomCommand.Execute(null);
            host.OpenSideSelectCommand.Execute(null);
            vm.PreviewFaction = FactionCatalog.GetById("fue");
            vm.CommitSideCommand.Execute(null);
            string stale = host.Model.FactionId;
            string local = TryObserve(host);

            vm.SeedPreviewLobbyForScreenshot();
            vm.ShowPreviewRoomForScreenshot();
            var player = vm.RoomSlots[0];
            player.ColorIndex = 13;
            File.WriteAllLines(Path.Combine(output, "LightConeColors.txt"), new[]
            {
                string.Join(",", host.ColorOptions.Select(c => c.Name)), host.ColorHex, player.ColorHex
            });
            File.WriteAllLines(Path.Combine(output, "LightConeChoices.txt"), new[]
            {
                stale, local, Cycle(vm.RoomSlots[1]), TryObserve(player), TryObserve(vm.RoomSlots[2])
            });

            string TryObserve(PlayerSlotViewModel slot)
            {
                slot.OpenSideSelectCommand.Execute(null);
                var observerView = new FactionSelector { DataContext = vm };
                Arrange(observerView);
                bool enabled = VisibleParts(observerView).OfType<Button>()
                    .Single(b => b.Command == vm.CommitObserverSideCommand).IsEnabled;
                vm.CommitObserverSideCommand.Execute(null);
                return $"{enabled},{slot.Model.FactionId}";
            }
        }
        finally { vm.Shutdown(); }

        InspectLightConeSurvivalAndGameOptions(output);
    }

    private static void InspectLightConeSurvivalAndGameOptions(string output)
    {
        var game = Directory.CreateDirectory(Path.Combine(output, "LightConeSurvivalFixture")).FullName;
        File.WriteAllText(Path.Combine(game, "ruleslc.ini"), "[General]");
        Directory.CreateDirectory(Path.Combine(game, "Resources"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Map Code"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Game Options"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Battle"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Survival"));

        File.WriteAllText(Path.Combine(game, "Resources", "GameOptions.ini"), @"[General]
Sides=盟军,回声,苏联,俄罗斯,军团,教会
InternalSideIndices=0,1,2,3,4,5,6
SpectatorInternalSideIndex=0
[RandomSelectors]
随机北方=2,3
allied=1,2
仅余一派=0,1
[MPColors]
深红=130,10,0,0
褐色=100,70,30,1
红色=180,0,0,2
橙色=255,150,40,3
黄色=255,210,30,4
草绿=180,220,20,5");
        File.WriteAllText(Path.Combine(game, "INI", "Map Code", "Survival.ini"), "; Survival");
        File.WriteAllText(Path.Combine(game, "INI", "Game Options", "NavalCombat.ini"), "[GAYARD]\nTechLevel=11");
        File.WriteAllText(Path.Combine(game, "INI", "Game Options", "NoSpawnPreview.ini"), "[General]\nSpy=1");
        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Battle\围困之都
2=Maps\Survival\围困之都
1001=Maps\Survival\SURVIVAL
[DisableNavalForcedOptions]
chkNavalCombat=false
[RestrictedBotMode]
UIName=受限电脑演练
DisallowedComputerPlayerSides=0,1,2,3,4
[Survival]
UIName=绝境逢生
CustomIniPath=INI\Map Code\Survival.ini
CoopDifficultyLevel=0
HumanPlayersOnly=true
[Maps\Battle\围困之都]
GameModes=标准对决-传统,RestrictedBotMode
[Maps\Survival\围困之都]
GameModes=Survival
MinPlayers=1
MaxPlayers=4
IsCoopMission=true
EnemyHouse0=0,11,4
[Maps\Survival\SURVIVAL]
GameModes=Survival
MinPlayers=1
MaxPlayers=4
Description=[4] 坚守-军事封锁
IsCoopMission=true
EnemyHouse0=0,11,4
EnemyHouse1=0,11,5
EnemyHouse2=0,11,6
DisallowedPlayerSides=0,1,2,3,4
DisallowedPlayerColors=5
ForcedOptions=DisableNavalForcedOptions");
        const string fourStarts = "[Header]\nNumberStartingPoints=4\nWaypoint1=15,25\nWaypoint2=35,45\nWaypoint3=55,65\nWaypoint4=75,85";
        File.WriteAllText(Path.Combine(game, "Maps", "Battle", "围困之都.map"), "[Basic]\nMultiplayerOnly=1\n" + fourStarts);
        File.WriteAllText(Path.Combine(game, "Maps", "Survival", "围困之都.map"), fourStarts);
        File.WriteAllText(Path.Combine(game, "Maps", "Survival", "SURVIVAL.map"), fourStarts);

        var saved = new SettingsService(Path.Combine(output, "survival-fixture.toml"), game);
        var vm = new MainViewModel(offline: true, settingsService: saved);
        try
        {
            vm.Settings.GameDirectory = game;
            vm.RefreshMaps();
            var host = vm.SkirmishSlots[0];

            // #181 + #200: Exercise the actual rendered FactionSelector fixed ComboBox & card selection path.
            host.OpenSideSelectCommand.Execute(null);
            var selectorView = new FactionSelector { DataContext = vm };
            Arrange(selectorView);
            var selectorCombo = VisibleParts(selectorView).OfType<ComboBox>()
                .SingleOrDefault(c => AutomationProperties.GetAutomationId(c) == "RandomSelectorCombo");
            string initialComboItems = selectorCombo == null
                ? "MISSING"
                : string.Join(",", selectorCombo.Items.OfType<FactionDefinition>().Select(f => f.NameZh));
            if (selectorCombo != null)
            {
                selectorCombo.SelectedIndex = 0;
                Arrange(selectorView);
                if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                    Capture(selectorView, Path.Combine(output, "LightConeRandomSelectors.png"));
            }
            VisibleParts(selectorView).OfType<Button>().Single(b => b.Command == vm.CommitSideCommand).Command.Execute(null);
            string renderedSelectorPick = $"{host.Model.FactionId}:{host.FactionNameZh}";

            // Clicking the rendered 盟军 card commits real "allied" (盟军), never hijacked by [RandomSelectors] allied=1,2!
            host.OpenSideSelectCommand.Execute(null);
            Arrange(selectorView);
            var alliedCardBtn = VisibleParts(selectorView).OfType<Button>()
                .Single(b => b.Command == vm.SelectFactionPreviewCommand &&
                             (b.CommandParameter as FactionDefinition)?.NameZh == "盟军");
            alliedCardBtn.Command.Execute(alliedCardBtn.CommandParameter);
            VisibleParts(selectorView).OfType<Button>().Single(b => b.Command == vm.CommitSideCommand).Command.Execute(null);
            string renderedAlliedPick = $"{host.Model.FactionId}:{host.FactionNameZh}";

            // #200 secondary: Favoriting Maps\Battle\围困之都 does not collide with Maps\Survival\围困之都.
            vm.IsMapSelectOpen = true;
            vm.MapBrowserSelected = vm.AllMaps.Single(m => m.FilePath.EndsWith(@"Battle\围困之都.map", StringComparison.OrdinalIgnoreCase));
            vm.ToggleMapFavorite();
            vm.ChooseMode("Survival");
            vm.MapBrowserSelected = vm.FilteredMaps.Single(m => m.FilePath.EndsWith(@"Survival\围困之都.map", StringComparison.OrdinalIgnoreCase));
            string survivalDupFavoriteAction = vm.FavoriteAction;
            vm.IsMapSelectOpen = false;

            // #189: AddSkirmishSlot immediately applies RestrictedBotMode computer side restrictions (sole allowed side = isaiah).
            vm.ChooseMode("RestrictedBotMode");
            vm.ConfirmMapSelectionCommand.Execute(null);
            vm.AddSkirmishSlotCommand.Execute(null);
            var addedBot = vm.SkirmishSlots.Last();
            string addedBotSummary = $"{addedBot.Model.FactionId},{addedBot.FactionNameZh}";

            // Restore host to allied (disallowed in SURVIVAL) and color 5 (disallowed in SURVIVAL), then switch to Survival.
            host.SetFaction("allied");
            host.ColorIndex = 5;

            vm.ChooseMode("Survival");
            vm.MapBrowserSelected = vm.FilteredMaps.Single(m => m.Id == "SURVIVAL");
            vm.ConfirmMapSelectionCommand.Execute(null);

            // Try to add a bot via command and via empty slot avatar click
            vm.AddSkirmishSlotCommand.Execute(null);
            if (vm.SkirmishSlots.Count > 1)
                vm.SkirmishSlots[1].CycleStateCommand.Execute(null);

            // Open rendered FactionSelector in Survival: 仅余一派 (0,1 with 0 banned) must be excluded from RandomSelectorCombo!
            host.OpenSideSelectCommand.Execute(null);
            Arrange(selectorView);
            var survivalCombo = VisibleParts(selectorView).OfType<ComboBox>()
                .SingleOrDefault(c => AutomationProperties.GetAutomationId(c) == "RandomSelectorCombo");
            string survivalComboItems = survivalCombo == null
                ? "MISSING"
                : string.Join(",", survivalCombo.Items.OfType<FactionDefinition>().Select(f => f.NameZh));
            bool observerAllowed = vm.CommitObserverSideCommand.CanExecute(null);
            vm.PreviewFaction = vm.BygoneFactions.First(f => f.Id == "allied");
            vm.CommitSideCommand.Execute(null);

            var spawn = Cylearun.Core.Ini.SpawnIniBuilder.BuildSkirmishIni(
                vm.SkirmishSlots.Select(s => s.Model).ToList(), vm.MatchOptions, vm.SelectedMap, randomSeed: 42);

            string coopRoomOutcome = RunCoopRoomHostLaunchCheck(game, output);

            File.WriteAllLines(Path.Combine(output, "LightConeSurvival.txt"), new[]
            {
                $"{initialComboItems}|{renderedSelectorPick}|{renderedAlliedPick}|{survivalComboItems}",
                $"{addedBotSummary}|{survivalDupFavoriteAction}",
                $"{vm.SelectedMap?.Id},{vm.CurrentModeTitle},{vm.CanAddSkirmishSlot},{vm.SkirmishSlots.Count(s => s.IsBot)}",
                $"{host.Model.FactionId},{host.ColorIndex},{host.ColorOptions.Count},{observerAllowed},{vm.AllowTeams},{host.TeamLabel}",
                $"{spawn.GetValue("Settings", "UIGameMode")},{spawn.GetValue("Settings", "MapID")},{spawn.GetValue("Settings", "PlayerCount")},{spawn.GetValue("Settings", "AIPlayers")},{spawn.GetValue("SpawnLocations", "Multi4")}",
                coopRoomOutcome
            });
        }
        finally { vm.Shutdown(); }
    }

    private static string RunCoopRoomHostLaunchCheck(string game, string output)
    {
        foreach (var file in new[]
        {
            "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix",
            "langmd.mix", "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
            "ruleslc.ini", "artlc.ini", "ailc.ini", "PatcherLoader.dll", "DynamicPatcher.dll",
            "DynamicPatcher/Projects/Projects.sln", "DynamicPatcher/compiler.config.json", "Bin/LcData01.mix"
        })
        {
            string full = Path.Combine(game, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (!File.Exists(full)) File.WriteAllText(full, "fixture");
        }

        string outcome = "NOT_RUN";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
        {
            try { outcome = await RunCoopRoomHostLaunchAsync(game, output, timeout.Token); }
            catch (Exception ex) { outcome = $"ERR:{ex.GetType().Name}:{ex.Message}"; }
            finally { frame.Continue = false; }
        });
        Dispatcher.PushFrame(frame);
        return outcome;
    }

    private static async Task<string> RunCoopRoomHostLaunchAsync(string game, string output, CancellationToken ct)
    {
        ValueTask SendLine(TcpClient socket, string line) =>
            socket.GetStream().WriteAsync(Encoding.UTF8.GetBytes(line + "\r\n"), ct);
        async Task<string> ReadIrcNotice(StreamReader input, string command)
        {
            while (await input.ReadLineAsync().WaitAsync(ct) is { } line)
                if (line.Contains("\u0001" + command + " ")) return line;
            throw new EndOfStreamException();
        }

        using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var master = new HttpClient(new RelayDirectory { Entry = $"{relay.Client.LocalEndPoint};Test;XX;Local;0;0;8;1;0;0;3;0" });
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var servers = new[] { ("127.0.0.1", new[] { ((IPEndPoint)listener.LocalEndpoint).Port }) };
        using var aliceIrc = new CnCNetIrcClient(servers, burstCapacity: 30, refillIntervalMs: 5);
        using var bobIrc = new CnCNetIrcClient(servers, burstCapacity: 30, refillIntervalMs: 5);
        var hostCoord = new CnCNetLobbyCoordinator(aliceIrc, new CnCNetTunnelService(master), initialAdvertiseDelayMs: 0, stateDebounceMs: 0);
        var guestCoord = new CnCNetLobbyCoordinator(bobIrc, new CnCNetTunnelService(master), initialAdvertiseDelayMs: 0, stateDebounceMs: 0);

        var hostSettings = new SettingsService(Path.Combine(output, "coop-host-vm.toml"), game);
        var guestSettings = new SettingsService(Path.Combine(output, "coop-guest-vm.toml"), game);
        var hostVm = new MainViewModel(offline: true, lobby: hostCoord, hasGameProcess: () => false, settingsService: hostSettings);
        var guestVm = new MainViewModel(offline: true, lobby: guestCoord, hasGameProcess: () => false, settingsService: guestSettings);
        try
        {
            foreach (var v in new[] { hostVm, guestVm })
            {
                v.Settings.GameDirectory = game;
                v.Settings.LaunchMethod = GameLaunchMethod.Custom;
                v.Settings.CustomExecutable = Path.Combine(Environment.SystemDirectory, "cmd.exe");
                v.Settings.CustomArguments = "/c exit 0";
                v.Settings.SyncVideoSettingsToRa2MdIni = false;
                v.RefreshMaps();
            }

            async Task<TcpClient> AcceptIrc(CnCNetIrcClient client, string nick)
            {
                var connect = client.ConnectAsync(nick, "8.37", ct);
                var sock = await listener.AcceptTcpClientAsync(ct);
                await SendLine(sock, $":server 001 {nick} :Welcome");
                await connect.WaitAsync(ct);
                return sock;
            }

            using var hostSock = await AcceptIrc(aliceIrc, "Alice");
            using var guestSock = await AcceptIrc(bobIrc, "Bob");
            using var fromHost = new StreamReader(hostSock.GetStream());
            using var fromGuest = new StreamReader(guestSock.GetStream());

            hostVm.SuppressAutoConnect = false;
            guestVm.SuppressAutoConnect = false;

            foreach (var coord in new[] { hostCoord, guestCoord })
            {
                var refresh = coord.RefreshTunnelsAsync(ct: ct);
                var pkt = await relay.ReceiveAsync(ct);
                await relay.SendAsync(pkt.Buffer, pkt.RemoteEndPoint, ct);
                await refresh.WaitAsync(ct);
            }
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            hostVm.ChooseMode("Survival");
            hostVm.MapBrowserSelected = hostVm.FilteredMaps.Single(m => m.Id == "SURVIVAL");
            hostVm.ConfirmMapSelectionCommand.Execute(null);
            hostVm.NewRoomName = "SurvivalCoop";
            hostVm.ConfirmCreateRoomCommand.Execute(null);
            await ReadIrcNotice(fromHost, "GAME");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            var createdRoom = hostCoord.ActiveRoom!.Room;
            var guestVerified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnGuestVerified(CnCNetRoomSession? s)
            {
                if (s?.VerifiedMap != null) guestVerified.TrySetResult();
            }
            guestCoord.RoomStateChanged += OnGuestVerified;
            await guestCoord.JoinRoomAsync(createdRoom, ct: ct);
            await SendLine(hostSock, $":server 353 Alice = {createdRoom.ChannelName} :@Alice Bob\r\n:server 366 Alice {createdRoom.ChannelName} :End");
            await SendLine(guestSock, ":Alice!user@host " + await ReadIrcNotice(fromHost, "LCMP"));
            await guestVerified.Task.WaitAsync(ct);
            guestCoord.RoomStateChanged -= OnGuestVerified;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            var guestUpdated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnGuestSeatApplied(CnCNetRoomSession? s)
            {
                if (s?.Slots.Any(x => x.Username == "Bob" && x.ColorIndex == 4) == true && !s.HasPendingSeat)
                    guestUpdated.TrySetResult();
            }
            guestCoord.RoomStateChanged += OnGuestSeatApplied;
            var guestSelfSlot = guestVm.RoomSlots.Single(s => s.IsHuman && s.Model.IsLocalPlayer);
            guestSelfSlot.ColorIndex = 4;
            var optReq = await ReadIrcNotice(fromGuest, "LCOPT");
            await SendLine(hostSock, ":Bob!user@host " + optReq);
            await SendLine(guestSock, ":Alice!user@host " + await ReadIrcNotice(fromHost, "LCMP"));
            await guestUpdated.Task.WaitAsync(ct);
            guestCoord.RoomStateChanged -= OnGuestSeatApplied;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            guestVm.ToggleRoomReadyCommand.Execute(null);
            var readyLine = await ReadIrcNotice(fromGuest, "LCREADY 1");
            var readyApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void WaitReady(CnCNetRoomSession? s)
            {
                if (s?.Slots.Any(x => x.Username == "Bob" && x.IsReady) == true) readyApplied.TrySetResult();
            }
            hostCoord.RoomStateChanged += WaitReady;
            await SendLine(hostSock, ":Bob!user@host " + readyLine);
            await readyApplied.Task.WaitAsync(ct);
            hostCoord.RoomStateChanged -= WaitReady;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);

            string? errorAtHandoff = "NOT_LAUNCHED";
            var launchedIniTcs = new TaskCompletionSource<Cylearun.Core.Ini.IniDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            hostCoord.MatchLaunchReady += (ini, _, _) =>
            {
                errorAtHandoff = hostVm.LobbyError;
                launchedIniTcs.TrySetResult(ini);
            };
            hostVm.StartMultiplayerMatchCommand.Execute(null);
            await ReadIrcNotice(fromHost, "LCMP");
            await ReadIrcNotice(fromHost, "STARTV3");
            var launchedIni = await launchedIniTcs.Task.WaitAsync(ct);

            return $"CoopRoomLaunch:{string.IsNullOrEmpty(errorAtHandoff)},{guestSelfSlot.TeamLabel},{launchedIni.GetValue("Settings", "PlayerCount")},{launchedIni.GetValue("Settings", "AIPlayers")},{launchedIni.GetValue("Settings", "AutoSurrender")}";
        }
        finally
        {
            listener.Stop();
            guestVm.Shutdown();
            hostVm.Shutdown();
        }
    }
}
