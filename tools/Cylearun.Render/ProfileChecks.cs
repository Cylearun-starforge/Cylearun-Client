using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using Cylearun.Core.Services;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectMatchReturn(string output)
    {
        var history = new MatchHistoryService(Path.Combine(output, $"records-{Guid.NewGuid():N}.toml"));
        var vm = new MainViewModel(offline: true, history: history);
        var previousWindow = Application.Current.MainWindow;
        var window = new Window
        {
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false,
            Width = 1, Height = 1, Left = -32000, Top = -32000, DataContext = vm
        };
        Application.Current.MainWindow = window;
        try
        {
            vm.Settings.CloseAfterLaunch = true;
            vm.SeedPreviewLobbyForScreenshot();
            vm.SelectedRoom = vm.AllRooms.First();
            vm.ShowPreviewRoomForScreenshot();
            var channel = vm.MultiplayerRoomChannel;
            using var report = File.CreateText(Path.Combine(output, "MatchReturn.txt"));
            void Return(string map, MatchConclusion conclusion)
            {
                window.Show();
                var process = new TaskCompletionSource<MatchConclusion>();
                var close = vm.CompleteMatchAsync(process.Task, new MatchContext(MatchKind.Multiplayer, map, "传统", "地联"));
                bool hidden = !window.IsVisible;
                process.SetResult(conclusion);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                bool sameRoom = !close.GetAwaiter().GetResult() && vm.IsInMultiplayerRoom && vm.MultiplayerRoomChannel == channel;
                report.WriteLine($"hidden={hidden} visible={window.IsVisible} room={sameRoom} {vm.StatusMessage} [{vm.LobbyError}]");
                if (conclusion.Outcome == SkirmishOutcome.Exited && vm.MatchRecords.FirstOrDefault() is { } latest)
                    report.WriteLine($"{latest.MapName} {latest.Result} {latest.Duration}");
            }
            Return("围困之都", new(SkirmishOutcome.Exited, new TimeSpan(1, 2, 3), 1, 336, true, "胜利"));
            Return("冰天雪地", new(SkirmishOutcome.Exited, new TimeSpan(0, 3, 9), 0, 448, true, "主动退出"));
            Return("抹茶月饼", new(SkirmishOutcome.Crashed, TimeSpan.FromSeconds(7), null, null, false, null));
            report.WriteLine($"{vm.MatchRecords.Count} {history.Load().Count}");

            using var local = File.CreateText(Path.Combine(output, "CloseAfterLaunch.txt"));
            void PlayLocal(bool raid, MatchConclusion conclusion)
            {
                var process = new TaskCompletionSource<MatchConclusion>();
                window.Show();
                var close = vm.CompleteMatchAsync(process.Task, new MatchContext(raid ? MatchKind.Raid : MatchKind.Skirmish,
                    "雪原", raid ? "突袭演练" : "传统", "地联"));
                local.WriteLine($"pending={!close.IsCompleted} count={history.Load().Count}");
                process.SetResult(conclusion);
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var records = history.Load();
                local.WriteLine($"close={close.GetAwaiter().GetResult()} visible={window.IsVisible} count={records.Count} {vm.StatusMessage}");
                if (conclusion.Outcome == SkirmishOutcome.Exited)
                    local.WriteLine($"{records[0].Mode} {records[0].Result} {records[0].Duration}");
            }
            PlayLocal(false, new(SkirmishOutcome.Exited, TimeSpan.FromSeconds(65), 1, 336, true, "胜利"));
            PlayLocal(true, new(SkirmishOutcome.Exited, TimeSpan.FromSeconds(24), 0, 448, false, "主动退出"));
            PlayLocal(false, new(SkirmishOutcome.Crashed, TimeSpan.FromSeconds(7), null, null, false, null));
        }
        finally
        {
            Application.Current.MainWindow = previousWindow;
            window.Close();
            vm.Shutdown();
            File.Delete(history.FilePath);
        }
    }

    private static void InspectProfile(string output)
    {
        InspectMatchReturn(output);
        var vm = new MainViewModel(offline: true);
        try
        {
            var view = new GlobalOverlays { DataContext = vm };
            void Click(string label)
            {
                var button = VisibleParts(view).OfType<Button>().Single(b =>
                    VisibleParts(b).OfType<TextBlock>().Any(text => text.Text == label));
                ((IInvokeProvider)new ButtonAutomationPeer(button)).Invoke();
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Arrange(view);
            }

            void ToggleLocked()
            {
                var check = VisibleParts(view).OfType<CheckBox>().Single(b => b.Content is "隐藏未获得");
                ((IToggleProvider)new CheckBoxAutomationPeer(check)).Toggle();
                Arrange(view);
            }

            void SelectCategory(string category)
            {
                var item = VisibleParts(view).OfType<ListBoxItem>().Single(b => Equals(b.Content, category));
                item.IsSelected = true;
                Arrange(view);
            }

            void Snapshot(string name)
            {
                Arrange(view);
                File.WriteAllLines(Path.Combine(output, name + ".txt"),
                    VisibleParts(view).OfType<TextBlock>().Select(block => block.Text));
                if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                    Capture(view, Path.Combine(output, name + ".png"));
            }

            vm.MatchRecords.Clear();
            vm.NavigateCommand.Execute("Campaign");
            vm.NavigateCommand.Execute("UserProfile");
            Snapshot("ProfileEmpty");
            Click("收藏");
            Snapshot("CollectionEmpty");
            Click("成就勋章");
            Snapshot("MedalsEmpty");
            ToggleLocked();
            Snapshot("MedalsHidden");
            ToggleLocked();
            vm.CloseAllOverlays();
            vm.MatchRecords.Add(new MatchRecordEntry { Mode = "战役", Result = "已启动" });
            vm.MatchRecords.Add(new MatchRecordEntry { Mode = "标准对决-传统", Result = "已退出" });
            vm.MatchRecords.Add(new MatchRecordEntry { Mode = "载入存档", Result = "已启动" });
            vm.NavigateCommand.Execute("UserProfile");
            Snapshot("Profile");
            Click("收藏");
            Snapshot("Collection");
            SelectCategory("战役");
            Snapshot("CampaignAchievements");
            Click("成就勋章");
            Snapshot("Medals");
            File.WriteAllLines(Path.Combine(output, "ActiveMedalCategory.txt"),
                VisibleParts(view).OfType<ListBoxItem>().Where(item => item.IsSelected)
                    .Select(item => (string)item.Content));
            ToggleLocked();
            Snapshot("MedalsEarned");
            SelectCategory("剧情");
            Snapshot("StoryHidden");
            ToggleLocked();
            Snapshot("StoryMedals");
            Click("个性化");
            Snapshot("Custom");
            Click("皮肤");
            Snapshot("Skins");
            Click("返回上层");
            Snapshot("ProfileAfterCollection");
            File.WriteAllText(Path.Combine(output, "ProfileScreen.txt"), vm.ScreenKey);

            Click("返回");
            vm.MatchRecords.Insert(0, new MatchRecordEntry { Mode = "突袭行动", Result = "已启动" });
            vm.MatchRecords.Insert(0, new MatchRecordEntry { Mode = "突袭演练", Result = "已退出" });
            vm.NavigateCommand.Execute("UserProfile");
            Snapshot("RaidProfile");
        }
        finally { vm.Shutdown(); }
    }
}
