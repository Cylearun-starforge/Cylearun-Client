using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Cylearun.Core.Models;
using Cylearun.Launcher;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectRaid(string output)
    {
        string game = Directory.CreateDirectory(Path.Combine(output, "RaidFixture")).FullName;
        var vm = new MainViewModel(offline: true);
        try
        {
            vm.CurrentScreen = AppScreen.DifficultActivity;
            vm.Settings.GameDirectory = Path.Combine(output, "MissingRaidFixture");
            vm.RefreshMaps();
            vm.OpenRaidCommand.Execute(vm.RaidMissions[0]);
            bool missing = vm.StartRaidMatchCommand.CanExecute(null);
            Directory.CreateDirectory(Path.Combine(game, "INI"));
            Directory.CreateDirectory(Path.Combine(game, "Maps", "Battle"));
            File.WriteAllText(Path.Combine(game, "INI", "CylearunMaps.ini"),
                @"[MultiMaps]
1=Maps\Battle\围困之都
[Maps\Battle\围困之都]
GameModes=标准对决-传统");
            File.WriteAllText(Path.Combine(game, "Maps", "Battle", "围困之都.map"),
                "[Basic]\nMultiplayerOnly=1\nMinPlayer=1\n[Header]\nNumberStartingPoints=2\nWaypoint1=15,25\nWaypoint2=35,45");
            vm.Settings.GameDirectory = game;
            vm.RefreshMaps();
            vm.SelectedMap = new GameMapInfo { Id = "浮岛", IsOfficial = false };
            vm.OpenRaidCommand.Execute(vm.RaidMissions[0]);
            var root = (FrameworkElement)new MainWindow { DataContext = vm }.Content;
            Arrange(root, new Size(1920, 1080));
            RecordColorConflict(root, output, "Raid");
            var name = VisibleParts(root).OfType<TextBlock>().FirstOrDefault(t => t.Text == "围困之都")?.Text;
            vm.RaidSlots[1].CycleStateCommand.Execute(null);
            vm.RaidSlots[0].OpenSideSelectCommand.Execute(null);
            Arrange(root, new Size(1920, 1080));
            var visible = VisibleParts(root).OfType<TextBlock>().Any(t => t.Text == "OBSERVER");
            vm.CommitRandomSideCommand.Execute(null);
            File.WriteAllLines(Path.Combine(output, "Raid.txt"), new[]
            {
                $"缺图可开始 {missing}", $"有图可开始 {vm.StartRaidMatchCommand.CanExecute(null)}",
                $"地图 {name}", $"座位 {vm.RaidSlots.Count}", $"队友 {vm.RaidSlots[1].State}",
                $"虚构聊天 {vm.RaidChatLines.Any(x => x.Contains("TESTID"))}", $"阵营可见 {visible}",
                $"遭遇战地图 {vm.SelectedMap?.Id}", $"阵营 {vm.RaidSlots[0].Model.FactionId}"
            });
            vm.CloseRaidRoomCommand.Execute(null);
            vm.CurrentScreen = AppScreen.Skirmish;
            vm.SelectedMap = vm.AllMaps.Single();
            vm.IsSatelliteOpen = true;
            File.WriteAllText(Path.Combine(game, "Maps", "Battle", "围困之都.intel.toml"),
                "Author='海风'\nBriefing='注意西桥。'");
            Arrange(root, new Size(1920, 1080));
            var refresh = VisibleParts(root).OfType<Button>().FirstOrDefault(t => t.Content is "刷新情报");
            refresh?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Arrange(root, new Size(1920, 1080));
            File.WriteAllText(Path.Combine(output, "RefreshedBriefing.txt"),
                VisibleParts(root).OfType<TextBlock>().FirstOrDefault(t => t.Text == "注意西桥。")?.Text);
            vm.IsSatelliteOpen = false;
            InspectCustomMapRefresh(output, game, vm, root);
            File.WriteAllText(Path.Combine(game, "Maps", "Battle", "围困之都.map"),
                "[Basic]\nMultiplayerOnly=1\nMinPlayer=7\n[Header]\nNumberStartingPoints=7\n" +
                string.Join("\n", Enumerable.Range(1, 7).Select(i => $"Waypoint{i}={i * 10},20")));
            vm.RefreshMaps();
            vm.OpenRaidCommand.Execute(vm.RaidMissions[0]);
            File.WriteAllText(Path.Combine(output, "RaidCapacity.txt"),
                $"{vm.AllMaps.Single().MinPlayers} 人可演练 {vm.StartRaidMatchCommand.CanExecute(null)}");
        }
        finally { vm.Shutdown(); }
    }
}
