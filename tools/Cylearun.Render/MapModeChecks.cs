using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Cylearun.Core.Models;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectMapModes(string output)
    {
        var game = Directory.CreateDirectory(Path.Combine(output, "MapModeFixture")).FullName;
        Directory.CreateDirectory(Path.Combine(game, "INI"));
        string battle = Directory.CreateDirectory(Path.Combine(game, "Maps", "Battle")).FullName;
        string custom = Directory.CreateDirectory(Path.Combine(game, "Maps", "Custom")).FullName;
        const string starts = "[Header]\nWaypoint1=15,25\nWaypoint2=35,45\nWaypoint3=55,65\nWaypoint4=75,85";
        File.WriteAllText(Path.Combine(custom, "浅滩.map"), "[Basic]\nMultiplayerOnly=1\n" + starts);
        File.WriteAllText(Path.Combine(custom, "战役.map"), "[Basic]\nMultiplayerOnly=0\n" + starts);
        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Battle\无限岛
503=Maps\Battle\冰天雪地
2002=Maps\Battle\石油大亨
[自由混战]
ForcedOptions=LockedRules
ForcedSpawnIniOptions=自由混战ForcedSpawnIniOptions
[LockedRules]
chkCrates=true
cmbCredits=2
[自由混战ForcedSpawnIniOptions]
GameMode=2
[短兵相接]
ForcedSpawnIniOptions=短兵相接ForcedSpawnIniOptions
[短兵相接ForcedSpawnIniOptions]
GameMode=1
[Maps\Battle\无限岛]
GameModes=标准对决-传统,RandomWar
MaxPlayers=2
[Maps\Battle\冰天雪地]
GameModes=标准对决-传统,自由混战,RandomWar
[Maps\Battle\石油大亨]
GameModes=短兵相接");
        foreach (string name in new[] { "冰天雪地", "无限岛", "石油大亨" })
            File.WriteAllText(Path.Combine(battle, name + ".map"),
                "[Header]\nNumberStartingPoints=5\nWaypoint1=15,25\nWaypoint2=35,45\nWaypoint3=55,65\nWaypoint4=75,85" +
                (name == "冰天雪地" ? "\nWaypoint5=90,90" : ""));

        var vm = new MainViewModel(offline: true);
        try
        {
            vm.Settings.GameDirectory = game;
            vm.RefreshMaps();
            vm.CurrentScreen = AppScreen.Skirmish;
            vm.SelectedMap = vm.AllMaps.Single(m => m.Id == "冰天雪地");
            var rules = new MatchRulesView { DataContext = vm };
            vm.OptCredits = 10000;
            vm.OptCrate = false;
            using (var switches = File.CreateText(Path.Combine(output, "ConfiguredRuleSwitch.txt")))
            {
                foreach (var mode in new[] { "自由混战", GameMatchOptions.TraditionalMode })
                {
                    vm.OptGameMode = mode;
                    Arrange(rules);
                    var crates = VisibleParts(rules).OfType<CheckBox>().Single(c => c.Content is "随机工具箱");
                    var cash = VisibleParts(rules).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "初始资金");
                    switches.WriteLine($"{vm.OptGameMode} {crates.IsChecked} {crates.IsEnabled} {cash.SelectedItem} {cash.IsEnabled}");
                }
            }
            var view = new SkirmishView { DataContext = vm };
            static Button? RandomButton(FrameworkElement parent)
            {
                Arrange(parent);
                return VisibleParts(parent).OfType<Button>().SingleOrDefault(b => b.Content is "随机选图");
            }
            using var picks = File.CreateText(Path.Combine(output, "RandomMapChoices.txt"));
            vm.IsMapSelectOpen = true;
            RandomButton(view)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            picks.WriteLine($"随机预览 {vm.MapBrowserSelected?.Id} {vm.SelectedMap?.Id} {vm.IsMapSelectOpen}");
            vm.MapSearchText = "无限";
            RandomButton(view)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            picks.WriteLine($"搜索 {vm.MapSearchText} {vm.MapBrowserSelected?.Id}");
            vm.ResetMapFilter();
            vm.MapBrowserSelected = vm.SelectedMap;
            using (File.Open(Path.Combine(battle, "无限岛.map"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                RandomButton(view)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                File.WriteAllText(Path.Combine(output, "RandomLockedMap.txt"), vm.MapBrowserSelected?.Id);
            }
            vm.IsMapSelectOpen = false;
            picks.WriteLine($"取消 {vm.SelectedMap?.Id}");
            void ChooseCloseQuarters()
            {
                vm.IsModeSelectOpen = true;
                vm.ModeSearch = "石油";
                Arrange(view);
                var card = VisibleParts(view).OfType<Button>().SingleOrDefault(b =>
                    b.DataContext is MainViewModel.ModeCard { Name: "短兵相接" } && b.IsEnabled);
                card?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Arrange(view);
            }

            using var log = File.CreateText(Path.Combine(output, "SkirmishModes.txt"));
            ChooseCloseQuarters();
            log.WriteLine($"候选 {vm.IsMapSelectOpen} {string.Join(",", vm.FilteredMaps.Select(m => m.Id))}");
            bool modeLabel = VisibleParts(view).OfType<MapBrowserView>().Any(browser =>
                VisibleParts(browser).OfType<TextBlock>().Any(t => t.Text == "短兵相接"));
            log.WriteLine($"选图标题 {modeLabel}");
            File.WriteAllText(Path.Combine(output, "CloseQuartersCustomMaps.txt"),
                VisibleParts(view).OfType<RadioButton>().Any(b => b.Content is "非官方地图").ToString());
            VisibleParts(view).OfType<Button>().SingleOrDefault(b => b.Content is "返回房间")?
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            log.WriteLine($"取消 {vm.OptGameMode} {vm.SelectedMap?.Id}");
            ChooseCloseQuarters();
            vm.ConfirmMapSelectionCommand.Execute(null);
            Arrange(view);
            log.WriteLine($"确认 {vm.OptGameMode} {vm.SelectedMap?.Id} {vm.IsMapSelectOpen}");
            log.WriteLine($"房间标题 {VisibleParts(view).OfType<TextBlock>().Any(t => t.Text == "短兵相接")}");

            vm.ChooseMode("标准对战[传统]");
            vm.ShowUnofficialMaps = true;
            vm.ConfirmMapSelectionCommand.Execute(null);
            vm.NavigateCommand.Execute("MultiplayerLobby");
            using var rooms = File.CreateText(Path.Combine(output, "CustomRoomMaps.txt"));
            rooms.WriteLine($"建房 {vm.SelectedMap?.Id}");
            rooms.WriteLine($"快速匹配 {vm.QuickMatchMapOptions.Any(m => m.Key == "浅滩")}");
            var lobby = new MultiplayerLobbyView { DataContext = vm };
            Arrange(lobby);
            var modeFilter = VisibleParts(lobby).OfType<ComboBox>().Single(c => c.ItemsSource == vm.QuickMatchModeOptions);
            var mapFilter = VisibleParts(lobby).OfType<ComboBox>().Single(c => c.ItemsSource == vm.QuickMatchMapOptions);
            using var quick = File.CreateText(Path.Combine(output, "QuickMatchMapModes.txt"));
            quick.WriteLine(string.Join(",", modeFilter.Items.Cast<object>()));
            mapFilter.SelectedItem = vm.QuickMatchMapOptions.First(m => m.Key == "无限岛");
            foreach (var mode in new[] { "自由混战", "短兵相接" })
            {
                modeFilter.SelectedItem = vm.QuickMatchModeOptions.FirstOrDefault(m => m.Key == mode);
                Arrange(lobby);
                quick.WriteLine($"{mapFilter.SelectedItem} {string.Join(",", mapFilter.Items.Cast<object>())}");
            }

            vm.SeedPreviewLobbyForScreenshot();
            vm.SelectedRoom!.GameVersion = "LC-0.9.01.06-R2";
            vm.ShowPreviewRoomForScreenshot();
            Arrange(lobby);
            var selector = VisibleParts(lobby).OfType<ComboBox>().Single(c =>
                AutomationProperties.GetName(c) == "当前模式");
            using var host = File.CreateText(Path.Combine(output, "HostMapModes.txt"));
            host.WriteLine(string.Join(",", selector.Items.Cast<object>()));
            foreach (string mode in new[] { "自由混战", "RandomWar", "短兵相接" })
            {
                selector.SelectedValue = mode;
                Arrange(lobby);
                host.WriteLine($"{selector.SelectedItem} {vm.OptGameMode} {vm.SelectedMap?.Id}");
            }
            selector.SelectedValue = "自由混战";
            vm.RoomSlots[3].State = SlotState.Bot;
            vm.RoomSlots[4].State = SlotState.Bot;
            selector.SelectedValue = "短兵相接";
            Arrange(lobby);
            using var limits = File.CreateText(Path.Combine(output, "HostMapLimits.txt"));
            limits.WriteLine($"{selector.SelectedItem} {vm.SelectedMap?.Id}");
            vm.RoomSlots[1].SetFaction("observer");
            selector.SelectedValue = "短兵相接";
            Arrange(lobby);
            limits.WriteLine($"{selector.SelectedItem} {vm.SelectedMap?.Id}");

            selector.SelectedValue = "标准对战[传统]";
            vm.IsMapSelectOpen = true;
            using var randomHost = File.CreateText(Path.Combine(output, "RandomHostMaps.txt"));
            RandomButton(lobby)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            randomHost.WriteLine($"四人 {vm.MapBrowserSelected?.Id} {vm.SelectedMap?.Id}");
            vm.MapSearchText = "无限岛";
            randomHost.WriteLine($"容量不足 {RandomButton(lobby)?.IsEnabled}");
            vm.MapSearchText = "";
            RandomButton(lobby)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            randomHost.WriteLine($"重新筛选 {vm.MapBrowserSelected?.Id} {vm.IsMapSelectOpen}");
            Arrange(lobby);
            var tab = VisibleParts(lobby).OfType<RadioButton>().SingleOrDefault(b => b.Content is "非官方地图");
            tab?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Arrange(lobby);
            rooms.WriteLine($"非官方 {string.Join(",", vm.FilteredMaps.Select(m => m.Id))}");
            vm.ConfirmMapSelectionCommand.Execute(null);
            rooms.WriteLine($"换图 {vm.SelectedMap?.Id} {vm.IsMapSelectOpen}");

            vm.IsMapSelectOpen = true;
            vm.RefreshCustomMaps();
            var button = RandomButton(lobby)!;
            var status = VisibleParts(lobby).OfType<TextBlock>().Single(t => t.Text == vm.CustomMapStatus);
            var back = VisibleParts(lobby).OfType<Button>().Single(b => b.Content is "返回房间");
            Rect Bounds(FrameworkElement el) => el.TransformToAncestor(lobby).TransformBounds(new Rect(el.RenderSize));
            File.WriteAllText(Path.Combine(output, "RandomMapLayout.txt"),
                (Bounds(status).Right < Bounds(button).Left && Bounds(button).Right < Bounds(back).Left).ToString());
            using var stale = File.CreateText(Path.Combine(output, "StaleRoomMaps.txt"));
            stale.WriteLine($"未变更 {vm.MapBrowserSelected == vm.SelectedMap}");
            vm.Settings.GameDirectory = Directory.CreateDirectory(Path.Combine(output, "OtherMapGame")).FullName;
            vm.ConfirmMapSelectionCommand.Execute(null);
            stale.WriteLine($"切换游戏目录 {vm.IsMapSelectOpen}");
            vm.Settings.GameDirectory = game;
            File.WriteAllText(Path.Combine(custom, "浅滩.map"), "[Basic]\nMultiplayerOnly=0\n" + starts);
            vm.ConfirmMapSelectionCommand.Execute(null);
            stale.WriteLine($"已变更 {vm.IsMapSelectOpen} {vm.CustomMapStatus.Contains("刷新")}");
            vm.RefreshCustomMaps();
            stale.WriteLine($"刷新 {vm.FilteredMaps.Count} {vm.ConfirmMapSelectionCommand.CanExecute(null)}");
        }
        finally { vm.Shutdown(); }

        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"), @"[MultiMaps]
1=Maps\Battle\冰天雪地
[NightOps]
UIName=极夜行动
ForcedOptions=LargeArmy
[LargeArmy]
cmbCredits=0
cmbStartingUnits=0
[Maps\Battle\冰天雪地]
GameModes=标准对决-传统,NightOps");
        var resources = Directory.CreateDirectory(Path.Combine(game, "Resources"));
        var options = Path.Combine(resources.FullName, "GameOptions.ini");
        File.WriteAllText(options, "[cmbCredits]\nItems=1000000,10000,20000\n[cmbStartingUnits]\nItems=20,0,1");
        string fixedStartMap = Path.Combine(custom, "固定开局.map");
        string forcedSpawnMap = Path.Combine(custom, "强制启动参数.map");
        var named = new MainViewModel(offline: true);
        try
        {
            named.Settings.GameDirectory = game;
            named.RefreshMaps();
            named.CurrentScreen = AppScreen.Skirmish;
            named.SelectedMap = named.AllMaps.Single(m => m.Id == "冰天雪地");
            var panel = new MatchRulesView { DataContext = named };
            named.OptCredits = 15000;
            named.OptUnitCount = 3;
            named.ModeSearch = "极夜";
            named.OptGameMode = "NightOps";
            File.WriteAllLines(Path.Combine(output, "ConfiguredModeLabel.txt"), new[]
            {
                named.ModeCards.SingleOrDefault()?.Name ?? "",
                named.QuickMatchModeOptions.Single(m => m.Key == "NightOps").Value,
                named.OptGameMode, named.CurrentModeTitle
            });
            using (var numbers = File.CreateText(Path.Combine(output, "ConfiguredNumbers.txt")))
            {
                foreach (var mode in new[] { "NightOps", GameMatchOptions.TraditionalMode })
                {
                    named.OptGameMode = mode;
                    Arrange(panel);
                    ComboBox Box(string title) => VisibleParts(panel).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == title);
                    var cash = Box("初始资金");
                    var units = Box("初始单位数");
                    numbers.WriteLine($"{cash.SelectedItem} {units.SelectedItem} {cash.Items.Contains(1000000)} {units.Items.Contains(20)}");
                }
            }

            File.WriteAllText(fixedStartMap,
                "[Basic]\nName=固定开局\nMultiplayerOnly=1\nCredits=5000\nUnitCount=0\n" + starts);
            File.WriteAllText(forcedSpawnMap,
                "[Basic]\nName=强制启动参数\nMultiplayerOnly=1\n" + starts + "\n[ForcedSpawnIniOptions]\nCredits=6500\nUnitCount=2");
            named.RefreshMaps();
            named.SelectedMap = named.AllMaps.Single(m => m.Id == "冰天雪地");
            named.OptGameMode = GameMatchOptions.TraditionalMode;
            named.OptCredits = 20000;
            named.OptUnitCount = 3;

            using var directNumbers = File.CreateText(Path.Combine(output, "DirectForcedNumbers.txt"));
            void PickCustomAndLog(string search)
            {
                named.IsMapSelectOpen = true;
                named.ShowUnofficialMaps = true;
                named.MapSearchText = search;
                named.ConfirmMapSelectionCommand.Execute(null);
                named.OptCredits = 10000;
                named.OptUnitCount = 5;
                Arrange(panel);
                var cash = VisibleParts(panel).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "初始资金");
                var units = VisibleParts(panel).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "初始单位数");
                directNumbers.WriteLine($"{named.SelectedMap?.Id} {cash.SelectedItem} {cash.IsEnabled} {units.SelectedItem} {units.IsEnabled} {named.RuleNotice}");
            }
            PickCustomAndLog("固定开局");
            PickCustomAndLog("强制启动参数");

            named.SelectedMap = named.AllMaps.Single(m => m.Id == "冰天雪地");
            Arrange(panel);
            {
                var cash = VisibleParts(panel).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "初始资金");
                var units = VisibleParts(panel).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "初始单位数");
                directNumbers.WriteLine($"{named.SelectedMap?.Id} {cash.SelectedItem} {cash.IsEnabled} {units.SelectedItem} {units.IsEnabled} {named.RuleNotice}");
            }
        }
        finally
        {
            named.Shutdown();
            File.Delete(options);
            if (File.Exists(fixedStartMap)) File.Delete(fixedStartMap);
            if (File.Exists(forcedSpawnMap)) File.Delete(forcedSpawnMap);
        }
    }
}
