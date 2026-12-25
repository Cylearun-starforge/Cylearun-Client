using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Cylearun.Core.Models;
using Cylearun.Launcher.Controls;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectPlayerSlots(string output)
    {
        var vm = new MainViewModel(offline: true);
        try
        {
            InspectSkirmishSeats(vm, output);
            InspectRoomSeats(vm, output);
        }
        finally { vm.Shutdown(); }
    }

    private static List<T> SlotControls<T>(FrameworkElement view, string id) where T : Control =>
        VisibleParts(view).OfType<T>().Where(c => c.IsEnabled && AutomationProperties.GetAutomationId(c) == id).ToList();

    // ContextMenu lives in a separate presentation source. Supply its placement target
    // as WPF does on right-click, without creating a visible desktop popup.
    private static IEnumerable<MenuItem> RemovalActions(FrameworkElement view)
    {
        foreach (var avatar in SlotControls<Button>(view, "Avatar"))
        {
            if (avatar.ContextMenu is not { } menu) continue;
            menu.PlacementTarget = avatar;
            Arrange(menu);
            foreach (var action in menu.Items.OfType<MenuItem>())
                if (action.IsEnabled && action.Command?.CanExecute(null) == true)
                    yield return action;
        }
    }

    private static void InspectSkirmishSeats(MainViewModel vm, string output)
    {
        vm.SelectedMap = new GameMapInfo { MaxPlayers = 4 };
        var view = new SkirmishView { DataContext = vm };
        Arrange(view);
        RecordColorConflict(view, output, "Skirmish");
        File.WriteAllLines(Path.Combine(output, "SkirmishTeams.txt"), SelectTeams(view));
        File.WriteAllLines(Path.Combine(output, "SkirmishColors.txt"), SelectColors(view));

        var hostColor = SlotControls<ComboBox>(view, "Color")[0];
        hostColor.SelectedIndex = 3;
        var add = VisibleParts(view).OfType<Button>().Single(b => b.Command == vm.AddSkirmishSlotCommand);
        add.Command.Execute(null);
        Arrange(view);
        File.WriteAllLines(Path.Combine(output, "SkirmishAddedColors.txt"),
            SlotControls<ComboBox>(view, "Color").Select(box => $"{box.SelectedValue}"));
        var actions = RemovalActions(view).ToList();
        if (System.Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1" &&
            actions.FirstOrDefault()?.Parent is ContextMenu { ActualWidth: > 0, ActualHeight: > 0 } menu)
            Capture(menu, Path.Combine(output, "SeatMenu.png"));
        var labels = string.Join(",", actions.Select(item => item.Header));
        actions.LastOrDefault()?.Command.Execute(null);
        Arrange(view);
        File.WriteAllLines(Path.Combine(output, "SkirmishRemove.txt"), new[]
        {
            labels, string.Join(",", vm.SkirmishSlots.Select(s => s.DisplayName)), add.Visibility.ToString()
        });

        // Return to two slots, add an AI through the empty seat, then remove it.
        actions.FirstOrDefault()?.Command.Execute(null);
        Arrange(view);
        var avatar = SlotControls<Button>(view, "Avatar").Last();
        avatar.Command?.Execute(null);
        Arrange(view);
        var starts = SlotControls<Button>(view, "Spawn");
        starts[1].Command.Execute(null);
        RemovalActions(view).FirstOrDefault()?.Command.Execute(null);
        Arrange(view);
        File.WriteAllLines(Path.Combine(output, "SkirmishLastSeat.txt"), vm.SkirmishSlots.Select(s => s.DisplayName));

        // The host now claims the removed AI's color and start.
        starts[0].Command.Execute(null);
        hostColor.SelectedIndex = 2;
        avatar.Command?.Execute(null);
        Arrange(view);
        File.WriteAllLines(Path.Combine(output, "ReactivatedBot.txt"),
            vm.SkirmishSlots.Select(slot => $"{slot.State},{slot.ColorIndex},{slot.SpawnText}"));
    }

    private static void InspectRoomSeats(MainViewModel vm, string output)
    {
        var guestSeats = new System.Collections.Generic.List<PlayerSlotViewModel>();
        var host = new PlayerSlot { State = SlotState.Human, IsHost = true, ColorIndex = 1, SpawnLocation = 1 };
        var guest = new PlayerSlot { State = SlotState.Human, IsLocalPlayer = true, ColorIndex = 4 };
        guestSeats.Add(new PlayerSlotViewModel(host, 0, _ => { }) { IsRoomSlot = true, CanEdit = false });
        guestSeats.Add(new PlayerSlotViewModel(guest, 1, _ => { }) { IsRoomSlot = true, LocalSlots = guestSeats });
        guestSeats[1].CycleSpawnCommand.Execute(null);
        guestSeats[1].ColorIndex = 1;
        File.WriteAllText(Path.Combine(output, "GuestSelection.txt"), $"{guest.SpawnLocation},{guest.ColorIndex},{host.ColorIndex}");
        vm.SelectedMap = new GameMapInfo
        {
            DisplayName = "围困之都", CoverImagePath = "DefaultMaps/围困之都.png", MaxPlayers = 4,
            SpawnPoints = new[] { new MapWaypointMarker { Index = 3 } }
        };
        vm.AllMaps.Clear();
        vm.AllMaps.Add(vm.SelectedMap);
        vm.SeedPreviewLobbyForScreenshot();
        vm.ShowPreviewRoomForScreenshot();
#if DEBUG || DEVELOPER
        var spawn = vm.GenerateCurrentSpawnIniPreview(out var commandLine);
        File.WriteAllText(Path.Combine(output, "RoomDryRun.txt"), commandLine + System.Environment.NewLine + spawn);
#endif
        var room = new MultiplayerLobbyView { DataContext = vm };
        Arrange(room);
        InspectRoomLayout(room, vm, output);
        InspectRoomOptions(room, vm, output);
        vm.SkirmishSlots[0].SetSpawnLocation(1);
        InspectRoomIntelligence(room, vm, output);
        InspectRoomMaps(room, vm, output);
        InspectRoomFactions(room, vm, output);
        RecordColorConflict(room, output, "Room");
        File.WriteAllLines(Path.Combine(output, "RoomTeams.txt"), SelectTeams(room));
        File.WriteAllLines(Path.Combine(output, "RoomColors.txt"), SelectColors(room));

        room.DataContext = new
        {
            IsInMultiplayerRoom = true, IsRoomHost = false, CanAddRoomAi = false, vm.RoomSlots,
            vm.MultiplayerRoomTitle, vm.MultiplayerRoomChannel, RoomActionText = "准备就绪",
            vm.OccupiedRoomSeats, vm.RoomCapacity, IsRoomLocked = false, vm.RoomChatLines,
            ActiveRoomSession = new { Room = new { MapName = "海港要塞", GameMode = "联合作战" } },
            SelectedMap = (GameMapInfo?)null, MultiplayerRoomTunnelSummary = "中继 01",
            vm.SendRoomChatCommand, vm.LeaveMultiplayerRoomCommand, vm.StartMultiplayerMatchCommand
        };
        Arrange(room);
        File.WriteAllLines(Path.Combine(output, "GuestRoomInfo.txt"),
            VisibleParts(room).OfType<TextBlock>().Select(t => t.Text));
        File.WriteAllLines(Path.Combine(output, "RoomGuest.txt"),
            VisibleParts(room).OfType<ComboBox>().Where(box => box.IsEnabled)
                .Select(AutomationProperties.GetAutomationId)
                .Concat(VisibleParts(room).OfType<CheckBox>().Where(box => box.IsEnabled).Select(AutomationProperties.GetName))
                .Concat(VisibleParts(room).OfType<Button>().Where(b => b.IsEnabled && b.DataContext is PlayerSlotViewModel slot &&
                    (b.Command == slot.CycleSpawnCommand || b.Command == slot.CycleFactionCommand ||
                     b.Command == slot.OpenSideSelectCommand || b.Command == slot.CycleStateCommand ||
                     b.Command == slot.CycleDifficultyCommand))
                    .Select(b => b.ToolTip?.ToString() ?? "未命名的席位操作")));
        bool guestCanRemove = RemovalActions(room).Any();
        room.DataContext = vm;
        Arrange(room);
        var actions = RemovalActions(room).ToList();
        File.WriteAllLines(Path.Combine(output, "RoomSeatActions.txt"), actions.Select(a => a.Header?.ToString() ?? ""));
        actions.SingleOrDefault(a => a.Header is "移除电脑")?.Command.Execute(null);
        Arrange(room);
        File.WriteAllText(Path.Combine(output, "RoomRemoveBot.txt"),
            $"{guestCanRemove},{vm.RoomSlots[2].State},{vm.RoomSlots[1].DisplayName}");
        if (System.Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
            CaptureRoomSizes(vm, output);
    }

    private static void RecordColorConflict(FrameworkElement view, string output, string mode)
    {
        var colors = SlotControls<ComboBox>(view, "Color");
        colors[0].SelectedIndex = colors[1].SelectedIndex;
        Arrange(view);
        File.WriteAllText(Path.Combine(output, mode + "ColorConflict.txt"),
            $"{colors[0].SelectedValue},{colors[1].SelectedValue}");
    }

    private static IEnumerable<string> SelectTeams(FrameworkElement view)
    {
        var teams = SlotControls<ComboBox>(view, "Team");
        yield return teams.Count.ToString();
        if (teams.Count < 2) yield break;
        var host = (PlayerSlotViewModel)teams[0].DataContext;
        var bot = (PlayerSlotViewModel)teams[^1].DataContext;
        yield return string.Join(",", teams[0].Items.Cast<object>());
        teams[0].SelectedIndex = 4;
        teams[^1].SelectedIndex = 0;
        Arrange(view);
        yield return $"{host.Model.Team},{bot.Model.Team}";
    }

    private static IEnumerable<string> SelectColors(FrameworkElement view)
    {
        var colors = SlotControls<ComboBox>(view, "Color");
        yield return colors.Count.ToString();
        if (colors.Count < 2) yield break;
        var host = (PlayerSlotViewModel)colors[0].DataContext;
        var bot = (PlayerSlotViewModel)colors[^1].DataContext;
        yield return string.Join(",", colors[0].Items.Cast<YrColorPalette.ColorOption>().Select(color => color.Name));
        colors[0].SelectedIndex = 13;
        colors[^1].SelectedIndex = 6;
        Arrange(view);
        yield return $"{host.Model.ColorIndex},{host.ColorHex},{bot.Model.ColorIndex},{bot.ColorHex}";
    }

    private static void RecordAvatarClicks(PlayerSlotRow row, string path)
    {
        Arrange(row);
        // Both halves of the badge overlap other controls in 自定义游戏.psd.
        var badge = VisibleParts(row).Single(part => AutomationProperties.GetAutomationId(part) == "Rank");
        File.WriteAllLines(path + ".badge.txt", new[] { 356, 391, 416, 434 }.Select(x =>
        {
            // Offscreen elements lack a PresentationSource, so InputHitTest always returns null.
            DependencyObject? hit = null;
            VisualTreeHelper.HitTest(row,
                child => child is UIElement { IsHitTestVisible: false } or UIElement { Visibility: not Visibility.Visible }
                    ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; },
                new PointHitTestParameters(new Point(x, 62)));
            return hit != null && (hit == badge || badge.IsAncestorOf(hit)) ? "徽章" : "其他";
        }));
        var avatar = VisibleParts(row).OfType<Button>()
            .Single(button => AutomationProperties.GetAutomationId(button) == "Avatar");
        var names = new List<string>();
        for (int i = 0; i < 2; i++)
        {
            if (avatar.IsEnabled && avatar.Command?.CanExecute(avatar.CommandParameter) == true)
                avatar.Command.Execute(avatar.CommandParameter);
            Arrange(row);
            var card = VisibleParts(row).Single(part => AutomationProperties.GetAutomationId(part) == "NameCard");
            names.Add(VisibleParts(card).OfType<TextBlock>().First().Text);
        }
        File.WriteAllLines(path + ".avatar.txt", names);
    }
}
