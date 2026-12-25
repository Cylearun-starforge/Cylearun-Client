using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Launcher.Controls;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectGuestMapRepair(string output)
    {
        var root = Directory.CreateDirectory(Path.Combine(output, "GuestMapFixture"));
        var path = Path.Combine(root.CreateSubdirectory("Maps/Battle").FullName, "Island.map");
        File.WriteAllText(Path.Combine(root.CreateSubdirectory("INI").FullName, "CylearunMaps.ini"),
            @"[MultiMaps]
1=Maps\Battle\Island
[Maps\Battle\Island]
GameModes=标准对决-传统");
        root.CreateSubdirectory("Bin");
        foreach (var file in new[] { "Syringe.exe", "gamemd.exe", "BINKW32.dll", "Blowfish.dll", "language.mix",
            "langmd.mix", "ra2.mix", "ra2md.mix", "Ares.dll", "Phobos.dll", "cncnet5.dll", "rename.dll",
            "Ladder.dll", "rulescy.ini", "artcy.ini", "Bin/CyData01.mix" })
            File.WriteAllText(Path.Combine(root.FullName, file), "");
        const string repaired = "[Header]\nWaypoint1=15,25\nWaypoint2=35,45";
        File.WriteAllText(path, repaired + "\nWaypoint3=55,65");
        var vm = new MainViewModel(offline: true);
        try
        {
            vm.Settings.GameDirectory = root.FullName;
            vm.RefreshMaps();
            vm.SelectedRoom = new MultiplayerRoomInfo { ChannelName = "#cy-test", HostName = "Alice",
                GameVersion = "8.37-R2", MapName = "Island", GameMode = "标准对决-传统",
                MapSha1 = "73f3706327b9b95e7da7bbe56f494c10473a5009" };
            vm.ShowPreviewRoomForScreenshot(false, RoomReadyBlocker.MapMismatch);
            using var result = File.CreateText(Path.Combine(output, "GuestMapRepair.txt"));
            result.WriteLine(vm.AllMaps.Single().MaxPlayers);
            File.WriteAllText(path, repaired);
            var command = vm.RefreshCustomMapsCommand;
            var frame = new DispatcherFrame();
            void OnChanged(object? sender, EventArgs args) { if (command.CanExecute(null)) frame.Continue = false; }
            command.CanExecuteChanged += OnChanged;
            Dispatcher.CurrentDispatcher.InvokeAsync(() => command.Execute(null));
            Dispatcher.PushFrame(frame);
            command.CanExecuteChanged -= OnChanged;
            using var map = RoomMapFile.OpenForRoom(vm.AllMaps, vm.SelectedRoom);
            try
            {
                new YrGameLauncherService().ValidateMatch(vm.Settings, map.Map);
                result.WriteLine($"{map.Map.DisplayName} {map.Map.MaxPlayers} validated");
            }
            catch (InvalidOperationException ex) { result.WriteLine(ex.Message); }
        }
        finally { vm.Shutdown(); }
    }

    private static void InspectRoomBadgeFit(string output)
    {
        var guest = new PlayerSlot { State = SlotState.Human, Username = "Nova", PingMs = 999,
            ReadyBlocker = RoomReadyBlocker.TunnelUnavailable };
        var row = new PlayerSlotRow { DataContext = new PlayerSlotViewModel(guest, 1, _ => { }) { IsRoomSlot = true } };
        var path = Path.Combine(output, "PlayerSlotRow.RoomGuest");
        Measure(row, path);
        row.Width = 340;
        Measure(row, path + ".340");
    }

    private static void InspectRoomReadiness(MultiplayerLobbyView room, MainViewModel vm, string output)
    {
        InspectGuestMapRepair(output);
        InspectRoomBadgeFit(output);
        bool ActionEnabled()
        {
            // Let WPF requery commands after the snapshot replaces the seats.
            room.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return VisibleParts(room).OfType<Button>().Single(b => b.Command == vm.StartMultiplayerMatchCommand).IsEnabled;
        }

        using var actions = File.CreateText(Path.Combine(output, "RoomReadyActions.txt"));
        using var report = File.CreateText(Path.Combine(output, "RoomReadiness.txt"));
        foreach (bool host in new[] { true, false })
        {
            vm.ShowPreviewRoomForScreenshot(host, RoomReadyBlocker.MissingMap);
            Arrange(room);
            var visible = VisibleParts(room).ToArray();
            var prompt = visible.OfType<TextBlock>().SingleOrDefault(t => AutomationProperties.GetAutomationId(t) == "RoomBlockerPrompt");
            report.WriteLine(prompt?.Text);
            if (!host)
            {
                var buttons = visible.OfType<Button>().Where(b => b.IsEnabled);
                report.WriteLine(buttons.SingleOrDefault(b => b.Command == vm.RefreshCustomMapsCommand)?.Content);
                report.WriteLine(buttons.SingleOrDefault(b => b.Command == vm.RefreshRoomsCommand)?.Content);
            }
            var blocked = ActionEnabled();
            vm.ShowPreviewRoomForScreenshot(host);
            Arrange(room);
            actions.WriteLine($"{(host ? "开始" : "准备")} {blocked} {ActionEnabled()}");
        }
        // Guest preview has read-only seats. The explanation must still be available on hover.
        var guest = vm.RoomSlots[1];
        using var badges = File.CreateText(Path.Combine(output, "RoomBadges.txt"));
        foreach (var blocker in new[] { RoomReadyBlocker.MissingMap, RoomReadyBlocker.MapMismatch,
            RoomReadyBlocker.RuleMismatch, RoomReadyBlocker.TunnelUnavailable, RoomReadyBlocker.None })
        {
            guest.Model.ReadyBlocker = blocker;
            guest.NotifyAll();
            Arrange(room);
            var status = VisibleParts(room).OfType<TextBlock>().SingleOrDefault(t =>
                t.DataContext == guest && AutomationProperties.GetAutomationId(t) == "RoomReadiness");
            var hint = status != null && (status.IsEnabled || ToolTipService.GetShowOnDisabled(status)) ? status.ToolTip : null;
            badges.WriteLine($"{status?.Text}|{hint}");
        }
        vm.ShowPreviewRoomForScreenshot();
        Arrange(room);
        report.WriteLine(VisibleParts(room).Count(t => AutomationProperties.GetAutomationId(t) == "RoomBlockerPrompt"));
    }

    private static void InspectRoomFactions(MultiplayerLobbyView room, MainViewModel vm, string output)
    {
        InspectRoomReadiness(room, vm, output);
        var guest = SlotControls<Button>(room, "FactionCard").ElementAtOrDefault(1);
        guest?.Command.Execute(null);
        using var report = File.CreateText(Path.Combine(output, "RoomFactions.txt"));
        report.WriteLine($"选择阵营 {vm.IsSideSelectOpen} {vm.EditingSlot?.DisplayName}");
        // A readiness update can replace the slot objects before the host confirms.
        vm.ShowPreviewRoomForScreenshot();
        vm.SelectFactionPreviewCommand.Execute(FactionCatalog.GetById("allied"));
        vm.CommitSideCommand.Execute(null);
        Arrange(room);
        report.WriteLine($"确认 {vm.RoomSlots[1].Model.FactionId} {vm.IsSideSelectOpen}");
        report.WriteLine($"可改席位类型 {SlotControls<Button>(room, "Avatar").Count(button => button.Command != null)}");
    }

    private static void InspectRoomOptions(MultiplayerLobbyView room, MainViewModel vm, string output)
    {
        var visible = VisibleParts(room).OfType<Control>().Where(control => control.IsEnabled).ToList();
        foreach (var toggle in visible.OfType<CheckBox>()) toggle.IsChecked = !toggle.IsChecked;
        foreach (var selector in visible.OfType<ComboBox>())
        {
            switch (AutomationProperties.GetName(selector))
            {
                case "初始资金": selector.SelectedItem = 25000; break;
                case "初始单位数": selector.SelectedItem = 5; break;
                case "游戏速度": selector.SelectedValue = 30; break;
            }
        }
        var options = vm.MatchOptions;
        File.WriteAllLines(Path.Combine(output, "RoomOptions.txt"), new[]
        {
            $"{options.Credits},{options.UnitCount},{options.Fps}",
            $"{options.Crate},{options.FastGame},{options.AllyInGame},{options.BuildOnAlly}",
            $"聊天 {visible.OfType<ListBox>().Any(box => box.ItemsSource == vm.RoomChatLines)}",
            $"大厅聊天 {visible.OfType<ListBox>().Any(box => box.ItemsSource == vm.ActiveLobbyChatLines)}"
        });
        void Click(string label)
        {
            VisibleParts(room).OfType<Button>().Single(b => b.Content as string == label)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Arrange(room);
        }
        using var report = File.CreateText(Path.Combine(output, "AllRoomRules.txt"));
        Click("全部规则");
        report.WriteLine($"打开 {vm.ShowRoomRules}");
        var time = VisibleParts(room).OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "战场时间");
        if (time.IsEnabled) time.SelectedValue = "18:00";
        Arrange(room);
        if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
            Capture(room, Path.Combine(output, "AllRoomRules.png"));
        Click("返回房间");
        report.WriteLine($"返回 {vm.ShowRoomRules} {vm.OptBattleTime}");
    }

    private static void InspectRoomMaps(MultiplayerLobbyView room, MainViewModel vm, string output)
    {
        using var report = File.CreateText(Path.Combine(output, "RoomMaps.txt"));
        var change = SlotControls<Button>(room, "ChangeRoomMap").SingleOrDefault();
        change?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Arrange(room);
        var confirm = VisibleParts(room).OfType<Button>().SingleOrDefault(button =>
            button.Command == vm.ConfirmMapSelectionCommand);
        report.WriteLine($"选择地图 {confirm != null}");
        if (confirm == null) return;
        report.WriteLine($"非官方入口 {VisibleParts(room).OfType<RadioButton>().Any(r => r.Content is "非官方地图")}");
        var small = new GameMapInfo { DisplayName = "狭道", MaxPlayers = 2 };
        var plain = new GameMapInfo { DisplayName = "平原", MaxPlayers = 6 };
        vm.AllMaps.Add(small);
        vm.AllMaps.Add(plain);
        vm.MapSearchText = "狭道";
        confirm.Command.Execute(null);
        report.WriteLine($"容量不足 {vm.SelectedMap?.DisplayName} {vm.IsMapSelectOpen}");
        vm.MapSearchText = "平原";
        confirm.Command.Execute(null);
        report.WriteLine($"更换成功 {vm.SelectedMap?.DisplayName} {vm.IsMapSelectOpen}");
        Arrange(room);
    }

    private static void InspectRoomIntelligence(MultiplayerLobbyView room, MainViewModel vm, string output)
    {
        var satellite = SlotControls<Button>(room, "RoomIntelligence").SingleOrDefault();
        satellite?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Arrange(room);
        var panel = VisibleParts(room).OfType<BattlefieldView>().SingleOrDefault();
        var point = panel == null ? null : VisibleParts(panel).OfType<Button>()
            .FirstOrDefault(button => button.CommandParameter is 3 && button.IsEnabled);
        point?.Command.Execute(3);
        File.WriteAllLines(Path.Combine(output, "RoomIntelligence.txt"), new[]
        {
            $"战场情报 {panel != null}", $"房主 {vm.RoomSlots[0].SpawnText}", $"遭遇战 {vm.SkirmishSlots[0].SpawnText}",
            $"刷新 {panel != null && VisibleParts(panel).OfType<Button>().Any(b => b.Content is "刷新情报")}"
        });
        vm.IsSatelliteOpen = false;
        Arrange(room);
    }

    private static void InspectRoomLayout(MultiplayerLobbyView room, MainViewModel vm, string output)
    {
        var visible = VisibleParts(room).ToArray();
        string Bounds(FrameworkElement element)
        {
            var rect = element.TransformToAncestor(room).TransformBounds(new Rect(element.RenderSize));
            return FormattableString.Invariant($"{rect.X:0.##},{rect.Y:0.##},{rect.Width:0.##},{rect.Height:0.##}");
        }

        File.WriteAllLines(Path.Combine(output, "RoomHostRefresh.txt"),
            visible.OfType<Button>().Where(button => button.IsEnabled && button.Command == vm.RefreshRoomsCommand)
                .Select(button => button.Content as string ?? ""));
        File.WriteAllLines(Path.Combine(output, "RoomLayout.txt"),
            visible.Where(element => AutomationProperties.GetAutomationId(element) == "Avatar").Select(Bounds)
                .Concat(visible.OfType<Image>().Where(image => image.Source != null &&
                    AutomationProperties.GetName(image) == "围困之都").Select(Bounds))
                .Concat(visible.OfType<Button>().Where(button => button.Command == vm.StartMultiplayerMatchCommand)
                    .Select(Bounds)));
    }

    private static void CaptureRoomSizes(MainViewModel vm, string output)
    {
        // Arrange only the window content. No HWND, connection or game is needed.
        vm.StatusMessage = "";
        vm.RoomChatLines.Clear();
        vm.SelectedMap = vm.AllMaps[0];
        vm.CurrentScreen = AppScreen.Skirmish;
        var window = new Cylearun.Launcher.MainWindow { DataContext = vm };
        var viewport = (FrameworkElement)window.Content;
        Arrange(viewport, new Size(1920, 1080));
        Capture(viewport, Path.Combine(output, "SkirmishWithBot.png"));

        vm.ShowPreviewRoomForScreenshot();
        vm.CurrentScreen = AppScreen.MultiplayerLobby;
        Arrange(viewport, new Size(1920, 1080));
        Capture(viewport, Path.Combine(output, "RoomWithBot.png"));

        vm.RoomChatLines.Clear();
        vm.RoomSlots[1].State = vm.RoomSlots[2].State = SlotState.Empty;
        viewport.DataContext = null;
        viewport.DataContext = vm;
        Arrange(viewport, new Size(1920, 1080));
        Capture(viewport, Path.Combine(output, "RoomSolo.png"));

        string[] otherPlayers = { "Commander_2", "CY_791a0cf5", "Atlas", "Vega", "Echo", "Luna", "Jade" };
        for (int i = 1; i < 8; i++)
        {
            var slot = vm.RoomSlots[i];
            slot.Model.Username = otherPlayers[i - 1];
            slot.Model.IsReady = i % 2 == 1;
            slot.Model.ColorIndex = i;
            slot.Model.FactionId = i % 2 == 1 ? "allied" : "soviet";
            slot.State = SlotState.Human;
        }
        vm.SelectedMap = new GameMapInfo
        {
            DisplayName = "北极圈", CoverImagePath = "DefaultMaps/北极圈.png", MaxPlayers = 8
        };
        vm.RoomChatLines.Add("<Commander_2> 已准备，等待开始。");
        viewport.DataContext = null;
        viewport.DataContext = vm;
        Arrange(viewport, new Size(1920, 1080));
        Capture(viewport, Path.Combine(output, "RoomFull.png"));

        vm.RoomSlots[2].Model.ReadyBlocker = RoomReadyBlocker.TunnelUnavailable;
        viewport.DataContext = null;
        viewport.DataContext = vm;
        Arrange(viewport, new Size(1920, 1080));
        Capture(viewport, Path.Combine(output, "RoomFullBlocked.png"));

        vm.RoomChatLines.Clear();
        vm.ShowPreviewRoomForScreenshot(isHost: false, blocker: RoomReadyBlocker.MissingMap);
        vm.SelectedMap = null;
        Arrange(viewport, new Size(1920, 1080));
        Capture(viewport, Path.Combine(output, "RoomGuestBlocked.png"));
        window.Close();
    }
}
