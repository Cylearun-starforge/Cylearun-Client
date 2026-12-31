#if DEBUG || DEVELOPER
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Cylearun.Core.Ini;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Diagnostics;
using Cylearun.Launcher;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectDeveloperDiagnostics(string output)
    {
        var root = Path.Combine(output, "ModSettings");
        var game = Path.Combine(root, "WorkbenchGame");
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Battle"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Test"));
        Directory.CreateDirectory(Path.Combine(game, "Maps", "Survival"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Map Code"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Game Options"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Custom"));

        foreach (string stub in new[]
        {
            "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix",
            "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
            "ruleslc.ini", "artlc.ini", "ailc.ini", "PatcherLoader.dll", "DynamicPatcher.dll",
            "DynamicPatcher/Projects/Projects.sln", "DynamicPatcher/compiler.config.json", "Bin/LcData01.mix"
        })
        {
            string fullStub = Path.Combine(game, stub);
            Directory.CreateDirectory(Path.GetDirectoryName(fullStub)!);
            File.WriteAllText(fullStub, "stub");
        }

        File.WriteAllText(Path.Combine(game, "ruleslc.ini"), "[#include]");
        string mapPath = Path.Combine(game, "Maps", "Battle", "冷战.map");
        File.WriteAllText(mapPath,
            "[Header]\r\nWaypoint1=10,10\r\nWaypoint2=40,40\r\n[Lighting]\r\nAmbient=1.000000\r\n");
        File.WriteAllText(Path.Combine(game, "Maps", "Test", "开箱子.map"),
            "[Basic]\r\nMinPlayer=2\r\nMaxPlayer=2\r\n[Header]\r\nNumberStartingPoints=1\r\nWaypoint1=256,41\r\n");
        File.WriteAllText(Path.Combine(game, "Maps", "Survival", "SURVIVAL.map"),
            "[Header]\r\nNumberStartingPoints=4\r\nWaypoint1=104,93\r\nWaypoint2=96,93\r\nWaypoint3=104,107\r\nWaypoint4=96,107\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"),
            "[MultiMaps]\r\n1=Maps\\Battle\\冷战\r\n1001=Maps\\Survival\\SURVIVAL\r\n9993=Maps\\Test\\开箱子\r\n" +
            "[Maps\\Battle\\冷战]\r\nGameModes=NightOps\r\n" +
            "[NightOps]\r\nUIName=极夜行动\r\nMapCodeIniName=NightOps.ini\r\n" +
            "[测试]\r\nForcedSpawnIniOptions=测试Spawn\r\n[测试Spawn]\r\nGameMode=1\r\n" +
            "[Survival]\r\nUIName=绝境逢生\r\nHumanPlayersOnly=true\r\n" +
            "[Maps\\Survival\\SURVIVAL]\r\nGameModes=Survival\r\nMinPlayers=1\r\nMaxPlayers=4\r\nIsCoopMission=true\r\nEnemyHouse0=0,11,4\r\nDescription=[4] 坚守-军事封锁\r\n" +
            "[Maps\\Test\\开箱子]\r\nGameModes=测试\r\nMinPlayers=1\r\nMaxPlayers=1\r\nDescription=[1] 随机工具箱测试地图\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "Map Code", "NightOps.ini"),
            "[Lighting]\r\nAmbient=0.650000\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "Game Options", "ConYard Start.ini"),
            "[Americans]\r\nStartInMultiplayer.WithConst=yes\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "Game Options", "DebugMode.ini"),
            "[#include]\r\n9999=INI\\Debug\\DebugINI.ini\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "Game Options", "NoSpawnPreview.ini"),
            "[Header]\r\nSize=0,0,0,0\r\n[Preview]\r\nSize=0,0,0,0\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "Custom", "ExtraLight.ini"),
            "[Lighting]\r\nAmbient=0.200000\r\n");
        File.WriteAllText(Path.Combine(game, "Maps", "Test", "任务关.map"),
            "[Basic]\r\nName=光锥脚本测试关\r\nMultiplayerOnly=0\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "BattleLC.ini"),
            "[Battles]\r\nText_Test=Text_Test\r\ntest01=TEST01\r\n" +
            "[Text_Test]\r\nDescription=—— *测试用关卡* ——\r\nSide=0\r\n" +
            "[TEST01]\r\nScenario=Maps\\Test\\任务关.map\r\nDescription=光锥脚本测试关\r\nSide=0\r\n");

        Directory.CreateDirectory(Path.Combine(root, "Game"));
        string legacy = Path.Combine(root, "settings.json");
        File.WriteAllText(legacy, "{\"username\":\"ModUser\",\"launchMethod\":4," +
            "\"customExecutable\":\"DebugOnly.exe\",\"customArguments\":\"-dev\"}");

        var vm = new MainViewModel(offline: true, settingsService: new SettingsService(legacy, root), hasGameProcess: () => false);
        try
        {
            var command = new YrGameLauncherService().ResolveSkirmishCommand(vm.Settings);
            File.WriteAllLines(Path.Combine(output, "ModStartup.txt"), new[]
            {
                vm.Username, Path.GetFileName(command.ExecutablePath), command.Arguments
            });

            IDiagnosticsHost host = vm;
            host.ApplyGameDirectoryOverride(game);
            host.UpdateLaunchProtocol(GameLaunchMethod.Custom, Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c exit 0");
            vm.Settings.SyncVideoSettingsToRa2MdIni = false;
            vm.OptGameMode = "NightOps";
            vm.SelectedMap = vm.AllMaps.Single(m => m.Id == "冷战");

            // Verify opening F12 while an editor holds an exclusive lock on the map or GlobalCode.ini never crashes.
            string globalCode = Path.Combine(game, "INI", "Map Code", "GlobalCode.ini");
            File.WriteAllText(globalCode, "[Lighting]\r\nRed=0.950000\r\n");
            bool lockedOpenSafe;
            using (new FileStream(globalCode, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var lockedWindow = new DiagnosticsWindow(host);
                lockedOpenSafe = lockedWindow.Content != null;
                lockedWindow.Close();
            }
            File.Delete(globalCode);

            var window = new DiagnosticsWindow(host);
            var view = (FrameworkElement)window.Content;
            Arrange(view, new Size(window.Width, window.Height));

            var tabs = VisibleParts(view).OfType<TabControl>().Single();
            string tabHeaders = string.Join(",", tabs.Items.OfType<TabItem>().Select(t => t.Header?.ToString()));
            bool SelectTab(string header)
            {
                var item = tabs.Items.OfType<TabItem>().FirstOrDefault(t => t.Header?.ToString() == header);
                if (item == null) return false;
                tabs.SelectedItem = item;
                Arrange(view, new Size(window.Width, window.Height));
                return true;
            }

            // Tab: Rule Overlays
            SelectTab("规则叠加");
            var overlayChecks = VisibleParts(view).OfType<CheckBox>().ToArray();
            string scannedLabels = string.Join(",", overlayChecks.Select(c => c.Content?.ToString()));

            string baseHash = MatchRuleFiles.Load(game, vm.SelectedMap!, new GameMatchOptions { GameMode = "NightOps" },
                network: true, host.ActiveDiagnosticOverlays).Hash;

            overlayChecks.Single(c => c.Content is "ConYard Start.ini").IsChecked = true;
            var custom = host.AddCustomDiagnosticOverlay(Path.Combine(game, "INI", "Custom", "ExtraLight.ini"));
            window.RebuildOverlayCheckboxes();
            Arrange(view, new Size(window.Width, window.Height));

            string overlayHash = MatchRuleFiles.Load(game, vm.SelectedMap!, new GameMatchOptions { GameMode = "NightOps" },
                network: true, host.ActiveDiagnosticOverlays).Hash;

            // Tab: Rule-Source Query (exercise real UI inputs + Query button + rendered TextBlocks)
            SelectTab("规则来源查询");
            var queryInputs = VisibleParts(view).OfType<TextBox>().ToArray();
            queryInputs[0].Text = "Lighting";
            queryInputs[1].Text = "Ambient";
            var queryBtn = VisibleParts(view).OfType<Button>().Single(b => b.Content is "查询来源");
            queryBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Arrange(view, new Size(window.Width, window.Height));
            var queryTexts = VisibleParts(view).OfType<TextBlock>().Select(t => t.Text).ToArray();
            bool hasRenderedSummary = queryTexts.Any(t =>
                t.Contains("[Lighting] Ambient = 0.200000", StringComparison.Ordinal) &&
                t.Contains("名称: 极夜行动", StringComparison.Ordinal) &&
                t.Contains("引擎 GameMode: (省略)", StringComparison.Ordinal));
            bool hasRenderedMapLayer = queryTexts.Any(t => t.Contains("原图 Map", StringComparison.Ordinal) && t.Contains("<未定义> -> 1.000000", StringComparison.Ordinal));
            bool hasRenderedModeLayer = queryTexts.Any(t => t.Contains("模式 Mode", StringComparison.Ordinal) && t.Contains("1.000000 -> 0.650000", StringComparison.Ordinal));
            bool hasRenderedOverlayLayer = queryTexts.Any(t => t.Contains("调试叠加 DebugOverlay", StringComparison.Ordinal) && t.Contains("0.650000 -> 0.200000", StringComparison.Ordinal));

            // Tab: Spawn / Map & Save preview (including export button gating when source map disappears)
            SelectTab("Spawn / 地图与存档");
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            var previewBox = VisibleParts(view).OfType<TextBox>().Single(t => t.IsReadOnly);
            bool hasSpawnSettings = previewBox.Text.Contains("[Settings]", StringComparison.Ordinal);

            var radios = VisibleParts(view).OfType<RadioButton>().ToArray();
            var spawnIniRadio = radios.Single(r => r.Content?.ToString()?.Contains("spawn.ini") == true);
            var spawnMapRadio = radios.Single(r => r.Content?.ToString()?.Contains("spawnmap.ini") == true);
            spawnMapRadio.IsChecked = true;
            Arrange(view, new Size(window.Width, window.Height));
            var copyBtn = VisibleParts(view).OfType<Button>().Single(b => b.Content is "复制预览");
            var exportBtn = VisibleParts(view).OfType<Button>().Single(b => b.Content is "导出当前预览");
            bool validExportEnabled = exportBtn.IsEnabled;
            bool hasConYard = previewBox.Text.Contains("StartInMultiplayer.WithConst=yes", StringComparison.Ordinal);
            bool hasExtraLight = previewBox.Text.Contains("Ambient=0.200000", StringComparison.Ordinal);

            // Switch active context to Campaign (Text_Test mission) while SelectedMap still holds a valid skirmish map:
            // spawn.ini previews Scenario=Maps\Test\任务关.map, while spawnmap.ini clears stale skirmish bytes and disables Copy/Export.
            vm.CurrentScreen = AppScreen.Campaign;
            vm.CampaignSubPage = CampaignSubPage.Archives;
            spawnIniRadio.IsChecked = true;
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            bool campaignSpawnIniOk = previewBox.Text.Contains(@"Scenario=Maps\Test\任务关.map", StringComparison.Ordinal) &&
                                      copyBtn.IsEnabled && exportBtn.IsEnabled;
            spawnMapRadio.IsChecked = true;
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            bool campaignSpawnMapGuarded = !previewBox.Text.Contains("Ambient=", StringComparison.Ordinal) &&
                                           !previewBox.Text.Contains("StartInMultiplayer.WithConst", StringComparison.Ordinal) &&
                                           previewBox.Text.Contains("spawnmap.ini", StringComparison.Ordinal) &&
                                           !copyBtn.IsEnabled && !exportBtn.IsEnabled;
            vm.CurrentScreen = AppScreen.Skirmish;
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));

            File.WriteAllBytes(mapPath, Array.Empty<byte>());
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            bool truncatedMapExportDisabled = !exportBtn.IsEnabled;

            File.Delete(mapPath);
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            bool missingMapExportDisabled = !exportBtn.IsEnabled;

            // Tab: Direct Test Maps / Survival Maps / Text_Test Missions listing & one-click launch
            bool scenariosListed = false;
            bool scenariosLaunched = false;
            if (SelectTab("测试图与测试关"))
            {
                var rowTexts = VisibleParts(view).OfType<TextBlock>().Select(t => t.Text).ToArray();
                scenariosListed =
                    rowTexts.Any(t => t.Contains(@"Maps\Test", StringComparison.Ordinal) && t.Contains("开箱子", StringComparison.Ordinal)) &&
                    rowTexts.Any(t => t.Contains(@"Maps\Survival", StringComparison.Ordinal) && t.Contains("坚守-军事封锁", StringComparison.Ordinal)) &&
                    rowTexts.Any(t => t.Contains("Text_Test", StringComparison.Ordinal) && t.Contains("TEST01", StringComparison.Ordinal));

                void ClickLaunchFor(string token)
                {
                    var prevSync = SynchronizationContext.Current;
                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                    try
                    {
                        var launchBtn = VisibleParts(view).OfType<Button>()
                            .First(b => b.Content is "一键启动" && b.Tag is string tag && tag.Contains(token, StringComparison.OrdinalIgnoreCase));
                        launchBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var deadline = Stopwatch.StartNew();
                        while (deadline.ElapsedMilliseconds < 4000)
                        {
                            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                            if (launchBtn.IsEnabled) break;
                            Thread.Sleep(15);
                        }
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    }
                    finally
                    {
                        SynchronizationContext.SetSynchronizationContext(prevSync);
                    }
                }

                string spawnFile = Path.Combine(game, "spawn.ini");
                string spawnMapFile = Path.Combine(game, "spawnmap.ini");

                ClickLaunchFor("开箱子");
                var crateSpawn = File.Exists(spawnFile) ? IniDocument.LoadFile(spawnFile) : new IniDocument();
                bool crateOk = crateSpawn.GetValue("Settings", "MapID") == @"Maps\Test\开箱子" &&
                               crateSpawn.GetValue("Settings", "PlayerCount") == "1";

                ClickLaunchFor("SURVIVAL");
                var survivalSpawn = File.Exists(spawnFile) ? IniDocument.LoadFile(spawnFile) : new IniDocument();
                bool survivalOk = survivalSpawn.GetValue("Settings", "MapID") == @"Maps\Survival\SURVIVAL" &&
                                  survivalSpawn.GetValue("Settings", "UIGameMode") == "绝境逢生" &&
                                  survivalSpawn.GetValue("Settings", "AIPlayers") == "1";

                File.WriteAllText(spawnMapFile, "SENTINEL-SPAWNMAP");
                var selectMissionBtn = VisibleParts(view).OfType<Button>()
                    .First(b => b.Content is "定位预览" && b.Tag is string tag && tag.Contains("TEST01", StringComparison.OrdinalIgnoreCase));
                selectMissionBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                bool selectMissionOk = vm.CurrentScreen == AppScreen.Campaign && vm.SelectedArchive?.Code == "TEST01";

                ClickLaunchFor("TEST01");
                var missionSpawn = File.Exists(spawnFile) ? IniDocument.LoadFile(spawnFile) : new IniDocument();
                bool missionOk = selectMissionOk &&
                                 missionSpawn.GetValue("Settings", "Scenario") == @"Maps\Test\任务关.map" &&
                                 File.ReadAllText(spawnMapFile) == "SENTINEL-SPAWNMAP";

                var statusBar = (TextBlock)window.FindName("Status")!;
                string crateMapPath = Path.Combine(game, "Maps", "Test", "开箱子.map");

                // 1. Edit indexed test map on disk -> click 刷新列表 -> click 一键启动: must reload fresh digest & write updated spawnmap.ini.
                File.AppendAllText(crateMapPath, "[Lighting]\r\nRed=0.770000\r\n");
                var refreshScenariosBtn = VisibleParts(view).OfType<Button>().Single(b => b.Content is "刷新列表");
                refreshScenariosBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Arrange(view, new Size(window.Width, window.Height));
                ClickLaunchFor("开箱子");
                bool editedRefreshLaunchOk = statusBar.Text.Contains("已启动", StringComparison.Ordinal) &&
                                             IniDocument.LoadFile(spawnMapFile).GetValue("Lighting", "Red") == "0.770000";

                // 2. Missing required Ares.dll on both skirmish test map and Text_Test mission must surface failure in F12 Status (never 已启动).
                string aresDll = Path.Combine(game, "Ares.dll");
                File.Delete(aresDll);
                ClickLaunchFor("开箱子");
                bool missingDllMapFailed = !statusBar.Text.Contains("已启动", StringComparison.Ordinal) &&
                                           statusBar.Text.Contains("Ares.dll", StringComparison.Ordinal);
                ClickLaunchFor("TEST01");
                bool missingDllMissionFailed = !statusBar.Text.Contains("已启动", StringComparison.Ordinal) &&
                                               statusBar.Text.Contains("Ares.dll", StringComparison.Ordinal);
                File.WriteAllText(aresDll, "stub");

                // 3. Exclusively locked .map during 一键启动 must not crash Dispatcher in ExecuteRuleQuery, must restore button, and report failure.
                bool lockedLaunchSafe;
                using (new FileStream(crateMapPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    ClickLaunchFor("开箱子");
                    var crateBtn = VisibleParts(view).OfType<Button>()
                        .First(b => b.Content is "一键启动" && b.Tag is string tag && tag.Contains("开箱子", StringComparison.OrdinalIgnoreCase));
                    lockedLaunchSafe = crateBtn.IsEnabled && !statusBar.Text.Contains("已启动", StringComparison.Ordinal);
                }

                scenariosLaunched = crateOk && survivalOk && missionOk &&
                                    editedRefreshLaunchOk && missingDllMapFailed && missingDllMissionFailed && lockedLaunchSafe;
            }

            // Verify F12 LoadExternalSaveFile on a CY root writes RA2CY.ini and leaves sentinel ra2md.ini untouched,
            // and PlayerSlotViewModel.ColorOptions stays empty when all palette positions are disallowed.
            string cyGame = Path.Combine(root, "CySaveWorkbench");
            Directory.CreateDirectory(Path.Combine(cyGame, "Bin"));
            foreach (string cyStub in new[]
            {
                "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix",
                "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
                "Ladder.dll", "rulescy.ini", "artcy.ini", "Bin/CyData01.mix"
            })
            {
                File.WriteAllText(Path.Combine(cyGame, cyStub), "stub");
            }
            File.WriteAllText(Path.Combine(cyGame, "RA2CY.ini"), "[Video]\r\nScreenWidth=800\r\n");
            File.WriteAllText(Path.Combine(cyGame, "ra2md.ini"), "VANILLA-SENTINEL");
            string extSave = Path.Combine(root, "ExternalCy.SAV");
            File.WriteAllText(extSave, "SAVE-BYTES");
            host.ApplyGameDirectoryOverride(cyGame);
            vm.Settings.SyncVideoSettingsToRa2MdIni = true;
            vm.Settings.ScreenWidth = 1440;
            host.LoadExternalSaveFile(extSave);
            bool cyExternalSaveRoutedOk =
                File.ReadAllText(Path.Combine(cyGame, "ra2md.ini")) == "VANILLA-SENTINEL" &&
                IniDocument.LoadFile(Path.Combine(cyGame, "RA2CY.ini")).GetValue("Video", "ScreenWidth") == "1440" &&
                File.Exists(Path.Combine(cyGame, "Saved Games", "ExternalCy.SAV"));

            vm.SelectedMap = new GameMapInfo
            {
                Id = "BanAllColors",
                DisplayName = "BanAllColors",
                MaxPlayers = 2,
                Modes = new[] { GameMatchOptions.TraditionalMode },
                ModeDefinitions = new[]
                {
                    new GameModeDefinition
                    {
                        Id = "标准对决-传统",
                        IsCoop = true,
                        DisallowedPlayerColors = Enumerable.Range(0, vm.GameOptions.Colors.Count).ToArray()
                    }
                }
            };
            bool emptyPaletteOk = vm.SkirmishSlots[0].ColorOptions.Count == 0;

            // #252: In a game root with valid LC files and ONLY an unindexed Maps\Test map (no MultiMaps),
            // launching the unindexed diagnostic map succeeds while bundled fallback previews in AllMaps remain refused!
            string unindexedOnlyGame = Path.Combine(root, "UnindexedOnlyWorkbench");
            Directory.CreateDirectory(Path.Combine(unindexedOnlyGame, "Maps", "Test"));
            foreach (string lcStub in new[]
            {
                "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix", "langmd.mix",
                "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
                "ruleslc.ini", "artlc.ini", "ailc.ini", "PatcherLoader.dll", "DynamicPatcher.dll",
                "DynamicPatcher/Projects/Projects.sln", "DynamicPatcher/compiler.config.json", "Bin/LcData01.mix"
            })
            {
                string p = Path.Combine(unindexedOnlyGame, lcStub);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, "stub");
            }
            File.WriteAllText(Path.Combine(unindexedOnlyGame, "Maps", "Test", "仅测试图.map"),
                "[Basic]\r\nName=仅测试图\r\nMultiplayerOnly=yes\r\nMinPlayer=1\r\nMaxPlayer=1\r\n[Header]\r\nNumberStartingPoints=1\r\nWaypoint1=120,120\r\n");
            Directory.CreateDirectory(Path.Combine(unindexedOnlyGame, "INI", "Game Options"));
            File.WriteAllText(Path.Combine(unindexedOnlyGame, "INI", "Game Options", "NoSpawnPreview.ini"),
                "[Header]\r\nSize=0,0,0,0\r\n[Preview]\r\nSize=0,0,0,0\r\n");

            host.ApplyGameDirectoryOverride(unindexedOnlyGame);
            vm.Settings.SyncVideoSettingsToRa2MdIni = false;
            var soloDiagnostic = host.AvailableTestScenarios.Single(s => s.RelativePath.EndsWith("仅测试图.map", StringComparison.OrdinalIgnoreCase));
            var prevSyncCtx = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            bool unindexedLaunchedOk;
            bool previewFallbackRefused;
            try
            {
                var launchTask = host.LaunchTestScenarioAsync(soloDiagnostic.Key);
                var waitSw = Stopwatch.StartNew();
                while (!launchTask.IsCompleted && waitSw.ElapsedMilliseconds < 4000)
                {
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Thread.Sleep(15);
                }
                launchTask.GetAwaiter().GetResult();
                string unindexedSpawn = Path.Combine(unindexedOnlyGame, "spawn.ini");
                unindexedLaunchedOk = File.Exists(unindexedSpawn);
                File.WriteAllText(unindexedSpawn, "SENTINEL-BEFORE-FALLBACK");

                vm.SelectedMap = vm.AllMaps.First();
                vm.SkirmishSlots[1].State = SlotState.Bot;
                vm.SkirmishSlots[1].Team = PlayerTeam.B;
                vm.StatusMessage = "";
                vm.StartSkirmishCommand.Execute(null);
                var fbSw = Stopwatch.StartNew();
                while (!vm.StartSkirmishCommand.CanExecute(null) && fbSw.ElapsedMilliseconds < 4000)
                {
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Thread.Sleep(15);
                }
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                previewFallbackRefused = vm.StatusMessage.Contains("未找到可用的遭遇战地图", StringComparison.Ordinal) &&
                                         File.ReadAllText(unindexedSpawn) == "SENTINEL-BEFORE-FALLBACK";
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevSyncCtx);
            }

            // Tab: Polygon Wireframe
            SelectTab("多边形热区");
            var wireframeCheck = VisibleParts(view).OfType<CheckBox>().Single();
            wireframeCheck.IsChecked = true;
            bool wireframeEnabled = host.ShowPolygonWireframes;

            // Verify bubbling F12 shortcut lets a child PreviewKeyDown/KeyDown recorder capture F12 first.
            int shortcutOpened = 0;
            bool recording = true;
            var stage = new Border();
            var recorder = new Border();
            stage.Child = recorder;
            App.BindWorkbenchShortcut(stage, () => shortcutOpened++);
            recorder.PreviewKeyDown += (_, e) => { if (recording && e.Key == Key.F12) e.Handled = true; };
            using (var hwnd = new HwndSource(new HwndSourceParameters("F12Check") { Width = 1, Height = 1 }))
            {
                var previewWhileRecording = new KeyEventArgs(Keyboard.PrimaryDevice, hwnd, 0, Key.F12)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                recorder.RaiseEvent(previewWhileRecording);
                if (!previewWhileRecording.Handled)
                {
                    recorder.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, hwnd, 0, Key.F12)
                    {
                        RoutedEvent = UIElement.KeyDownEvent
                    });
                }

                recording = false;
                var previewNormal = new KeyEventArgs(Keyboard.PrimaryDevice, hwnd, 0, Key.F12)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent
                };
                recorder.RaiseEvent(previewNormal);
                if (!previewNormal.Handled)
                {
                    recorder.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, hwnd, 0, Key.F12)
                    {
                        RoutedEvent = UIElement.KeyDownEvent
                    });
                }
            }
            bool f12BubblingOk = shortcutOpened == 1;

            File.WriteAllLines(Path.Combine(output, "ModDiagnostics.txt"), new[]
            {
                $"Tabs {tabHeaders}",
                $"Overlays {scannedLabels}",
                $"CustomAdded {custom.RelativePath}",
                $"SpawnIni [Settings] {hasSpawnSettings}",
                $"SpawnMap {(hasConYard ? "StartInMultiplayer.WithConst=yes" : "missing")} {(hasExtraLight ? "Ambient=0.200000" : "missing")} ExportGuard={validExportEnabled && truncatedMapExportDisabled && missingMapExportDisabled}",
                $"CampaignMapPreviewGuard {campaignSpawnIniOk && campaignSpawnMapGuarded}",
                $"TestScenarios Listed={scenariosListed} Launched={scenariosLaunched}",
                $"CyExternalSaveAndPalette CySave={cyExternalSaveRoutedOk} EmptyPalette={emptyPaletteOk}",
                $"PreviewFallbackGuard UnindexedLaunch={unindexedLaunchedOk} PreviewRefused={previewFallbackRefused}",
                $"RuleHashChanged {overlayHash != baseHash}",
                $"RuleSourceUI {hasRenderedSummary && hasRenderedMapLayer && hasRenderedModeLayer && hasRenderedOverlayLayer}",
                $"LockedOpenSafe {lockedOpenSafe}",
                $"F12Bubbling {f12BubblingOk}",
                $"Wireframe {wireframeEnabled}"
            });

            if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                Capture(view, Path.Combine(output, "ModDiagnostics.png"));

            host.ShowPolygonWireframes = false;
            host.ClearDiagnosticOverlays();
            window.Close();
        }
        finally { vm.Shutdown(); }
    }
}
#endif
