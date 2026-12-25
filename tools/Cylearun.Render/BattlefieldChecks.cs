using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Cylearun.Core.Models;
using Cylearun.Launcher.Views;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectCustomMapRefresh(string output, string game, MainViewModel vm, FrameworkElement root)
    {
        vm.IsMapSelectOpen = true;
        vm.ShowUnofficialMaps = true;
        vm.MapSearchText = "沿岸";
        Arrange(root, new Size(1920, 1080));
        var refresh = VisibleParts(root).OfType<Button>().FirstOrDefault(b => b.Content is "刷新地图");
        string dir = Directory.CreateDirectory(Path.Combine(game, "Maps", "Custom")).FullName;
        string path = Path.Combine(dir, "沿岸岛屿.map");
        File.WriteAllText(path, "[Basic]\nMultiplayerOnly=1\n[Header]\nWaypoint1=15,25\nWaypoint2=35,45");
        File.WriteAllText(Path.ChangeExtension(path, ".intel.toml"), "Author='灯塔'");
        File.WriteAllText(Path.Combine(dir, "沿岸任务.map"), "[Basic]\nMultiplayerOnly=0");
        refresh?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int count = vm.FilteredMaps.Count;
        var candidate = vm.MapBrowserSelected;
        File.Delete(path);
        refresh?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        File.WriteAllLines(Path.Combine(output, "RescanMaps.txt"), new[]
        {
            $"找到 {count}", $"候选 {candidate?.DisplayName}", $"作者 {candidate?.Author}",
            $"房间 {vm.SelectedMap?.DisplayName}", $"移除后可确认 {vm.ConfirmMapSelectionCommand.CanExecute(null)}",
            $"搜索 {vm.MapSearchText}"
        });
        vm.IsMapSelectOpen = false;
    }

    private static void InspectBattlefield(string output)
    {
        var map = new GameMapInfo
        {
            DisplayName = "浮岛", Theater = "雪地", Author = "北风", SizeLabel = "72 × 84",
            Preview = new MapPreview(2, 1, new byte[] { 15, 38, 62, 41, 49, 60 }),
            Landmarks = new[] { new MapLandmark { X = .58, Y = .5, Label = "浮桥" } },
            SpawnPoints = new[] { new MapWaypointMarker { Index = 1, NormX = .25, NormY = .75 } }
        };
        var view = new SkirmishView
        {
            DataContext = new { SelectedMap = map, IsSatelliteOpen = true, IsMapSelectOpen = false, IsSideSelectOpen = false }
        };
        Arrange(view);
        var parts = VisibleParts(VisibleParts(view).OfType<BattlefieldView>().Single()).ToList();
        var image = parts.OfType<Image>().FirstOrDefault(x => x.Source is BitmapSource { PixelWidth: 2, PixelHeight: 1 });
        var pin = parts.OfType<Button>().FirstOrDefault(x => x.CommandParameter is 1);
        var lines = parts.OfType<TextBlock>().Select(x => x.Text).ToList();
        if (image != null && pin != null)
        {
            var center = pin.TranslatePoint(new Point(pin.ActualWidth / 2, pin.ActualHeight / 2), image);
            lines.Add(FormattableString.Invariant($"点位 {center.X/image.ActualWidth:F3},{center.Y/image.ActualHeight:F3}"));
        }
        File.WriteAllLines(Path.Combine(output, "Battlefield.txt"), lines);
        InspectSkirmishStarts(output);
        InspectSkirmishCapacity(output);
        InspectLandmarkRefresh(output);
        InspectCrowdedTerrain(output);
        InspectRaid(output);
        InspectCampaignIndex(output);
        // This fixture checks the write error against an isolated directory even during a playtest.
        var vm = new MainViewModel(offline: true, hasGameProcess: () => false);
        try
        {
            vm.SelectedMap = new GameMapInfo
            {
                DisplayName = "无图预览测试", MaxPlayers = 2, SpawnPoints = new[]
                {
                    new MapWaypointMarker { Index = 1 }, new MapWaypointMarker { Index = 2 }
                },
                Landmarks = new[] { new MapLandmark { X = .5, Y = .5, Label = "堤坝" } }
            };
            var noImage = new BattlefieldView { DataContext = vm };
            Arrange(noImage, new Size(1920, 1080));
            var fallback = VisibleParts(noImage).OfType<Button>().Where(b => b.CommandParameter is int).ToList();
            var second = fallback.FirstOrDefault(b => b.CommandParameter is 2);
            second?.Command?.Execute(second.CommandParameter);
            string occupied = vm.StatusMessage;
            vm.SkirmishSlots[1].SetSpawnLocation(0);
            second?.Command?.Execute(second.CommandParameter);
            File.WriteAllLines(Path.Combine(output, "NoTerrain.txt"), new[]
            {
                $"可用编号 {string.Join(",", fallback.Select(b => b.CommandParameter))}",
                occupied,
                $"出生点 {vm.SkirmishSlots[0].Model.SpawnLocation}",
                $"人数 {VisibleParts(noImage).OfType<TextBlock>().Any(t => t.Text == "2 人")}",
                $"定位提示 {VisibleParts(noImage).OfType<TextBlock>().Any(t => t.Text == "选择标记定位")}"
            });
            vm.AllMaps.Clear();
            vm.AllMaps.Add(map);
            vm.SelectedMap = map;
            vm.MapBrowserSelected = map;
            vm.IsMapSelectOpen = true;
            vm.MapSearchText = "北风";
            int byAuthor = vm.FilteredMaps.Count;
            vm.MapSearchText = "不存在的战区";
            var canConfirm = vm.ConfirmMapSelectionCommand.CanExecute(null);
            vm.ConfirmMapSelectionCommand.Execute(null);
            vm.AssignSpawnFromSatelliteCommand.Execute(1);
            vm.AssignSpawnFromSatelliteCommand.Execute("Random");
            File.WriteAllLines(Path.Combine(output, "MapChoices.txt"), new[]
            {
                $"作者匹配 {byAuthor}", $"空结果可确认 {canConfirm}", $"仍在选图 {vm.IsMapSelectOpen}",
                $"出生点 {vm.SkirmishSlots[0].SpawnText}"
            });
            vm.IsMapSelectOpen = false;
            vm.AllMaps.Add(new GameMapInfo { DisplayName = "非官方海岛", IsOfficial = false });
            vm.IsModeSelectOpen = true;
            vm.ModeSearch = "海岛";
            view.DataContext = vm;
            Arrange(view);
            var choose = VisibleParts(view).OfType<Button>().Single(b => b.Content is "选择战区地图");
            choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            File.WriteAllText(Path.Combine(output, "CustomMapChoice.txt"), vm.MapBrowserSelected?.DisplayName ?? "");
            // A directory occupying spawn.ini makes the write fail before any process can start.
            var blocked = Directory.CreateDirectory(Path.Combine(output, "ReadOnlyGame")).FullName;
            Directory.CreateDirectory(Path.Combine(blocked, "spawn.ini"));
            File.WriteAllBytes(Path.Combine(blocked, "gamemd.exe"), Array.Empty<byte>());
            vm.Settings.GameDirectory = blocked;
            vm.Settings.LaunchMethod = GameLaunchMethod.DirectGamemd;
            File.WriteAllText(Path.Combine(blocked, "FAN_DAWN.MAP"), "[Basic]\nMultiplayerOnly=0");
            vm.CampaignSubPage = CampaignSubPage.FanMissions;
            string message;
            try
            {
                vm.StartCampaignCommand.Execute(null);
                message = vm.StatusMessage;
            }
            catch (Exception ex) { message = ex.GetType().Name; }
            File.WriteAllText(Path.Combine(output, "CampaignWriteFailure.txt"), message);
            var save = Path.Combine(blocked, "Test.SAV");
            File.WriteAllText(save, "sample");
            vm.IsLoadSaveOpen = true;
            bool before = vm.LaunchSelectedSaveCommand.CanExecute(null);
            File.Delete(save);
            vm.LaunchSelectedSaveCommand.Execute(null);
            File.WriteAllLines(Path.Combine(output, "RemovedSave.txt"), new[]
            {
                $"已有存档 {before}", $"移除后可载入 {vm.LaunchSelectedSaveCommand.CanExecute(null)}", vm.StatusMessage
            });
        }
        finally { vm.Shutdown(); }
    }

    private static GameMapInfo SkirmishMap(string name, int capacity) => new()
    {
        DisplayName = name, MaxPlayers = capacity,
        SpawnPoints = Enumerable.Range(1, capacity).Select(i => new MapWaypointMarker { Index = i }).ToArray()
    };

    private static void InspectSkirmishStarts(string output)
    {
        var vm = new MainViewModel(offline: true);
        try
        {
            var small = SkirmishMap("狭道", 2);
            vm.AllMaps.Add(small);
            vm.SelectedMap = SkirmishMap("平原", 4);
            var host = vm.SkirmishSlots[0];
            var bot = vm.SkirmishSlots[1];
            host.CycleSpawnCommand.Execute(null);
            string first = host.SpawnText;
            vm.IsMapSelectOpen = true;
            vm.MapBrowserSelected = small;
            vm.ConfirmMapSelectionCommand.Execute(null);
            string afterSwitch = host.SpawnText;
            host.CycleSpawnCommand.Execute(null);
            string available = host.SpawnText;
            host.CycleSpawnCommand.Execute(null);
            File.WriteAllLines(Path.Combine(output, "SkirmishStarts.txt"), new[]
            {
                first, vm.SelectedMap!.DisplayName, afterSwitch, available, host.SpawnText, bot.SpawnText
            });
        }
        finally { vm.Shutdown(); }
    }

    private static void InspectSkirmishCapacity(string output)
    {
        var vm = new MainViewModel(offline: true);
        try
        {
            var large = SkirmishMap("平原", 4);
            var small = SkirmishMap("狭道", 2);
            vm.AllMaps.Add(large);
            vm.AllMaps.Add(small);
            vm.SelectedMap = large;
            vm.AddSkirmishSlotCommand.Execute(null);
            vm.SkirmishSlots.Last().SetFaction("soviet");
            void ChooseSmallMap()
            {
                vm.IsMapSelectOpen = true;
                vm.MapBrowserSelected = small;
                vm.ConfirmMapSelectionCommand.Execute(null);
            }

            string Seats() => string.Join(",", vm.SkirmishSlots.Select(s => s.IsEmpty ? "空位" : s.Model.FactionId));
            ChooseSmallMap();
            string firstAttempt = $"{vm.SelectedMap?.DisplayName} {vm.IsMapSelectOpen} {Seats()}";
            string warning = vm.StatusMessage;
            vm.IsMapSelectOpen = false;
            vm.SkirmishSlots[1].RemoveCommand.Execute(null);
            ChooseSmallMap();
            vm.AddSkirmishSlotCommand.Execute(null);
            File.WriteAllLines(Path.Combine(output, "SkirmishCapacity.txt"), new[]
            {
                firstAttempt, warning, $"{vm.SelectedMap?.DisplayName} {vm.IsMapSelectOpen} {Seats()}"
            });

            // A refresh can replace the selected map without going through the chooser.
            vm.NavigateCommand.Execute("Skirmish");
            vm.SelectedMap = large;
            vm.AddSkirmishSlotCommand.Execute(null);
            vm.SelectedMap = small;
            File.WriteAllText(Path.Combine(output, "SkirmishChangedCapacity.txt"), vm.StatusMessage);
#if DEBUG || DEVELOPER
            string preview;
            try { preview = vm.GenerateCurrentSpawnIniPreview(out _); }
            catch (InvalidOperationException ex) { preview = ex.Message; }
            File.WriteAllText(Path.Combine(output, "SkirmishCapacityPreview.txt"), preview);
#endif
        }
        finally { vm.Shutdown(); }
    }

    private static void InspectLandmarkRefresh(string output)
    {
        var marks = new System.Collections.ObjectModel.ObservableCollection<MapLandmark>();
        var map = new GameMapInfo { Preview = new MapPreview(6, 3, new byte[54]), Landmarks = marks };
        var view = new BattlefieldView { DataContext = new { SelectedMap = map } };
        var size = new Size(1920, 1080);
        Arrange(view, size);
        var terrain = VisibleParts(view).OfType<Image>().Single();
        string ColorAtPin()
        {
            Arrange(view, size);
            var p = terrain.TranslatePoint(new Point(terrain.ActualWidth / 4, terrain.ActualHeight / 4), view);
            var bitmap = new RenderTargetBitmap(1920, 1080, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(view);
            var bgra = new byte[4];
            bitmap.CopyPixels(new Int32Rect((int)p.X, (int)p.Y, 1, 1), bgra, 4, 0);
            return $"#{bgra[2]:X2}{bgra[1]:X2}{bgra[0]:X2}";
        }
        marks.Add(new MapLandmark { X = .25, Y = .25, Label = "补给站" });
        string added = ColorAtPin();
        marks.Clear();
        File.WriteAllLines(Path.Combine(output, "LandmarkRefresh.txt"), new[] { added, ColorAtPin() });
    }

    private static void InspectCrowdedTerrain(string output)
    {
        var marks = Enumerable.Range(0, 24).Select(i => new MapLandmark
        {
            Label = $"渡口附近的补给站和瞭望台 {i + 1}",
            X = i < 4 ? i % 2 : .50 + (i % 4) * .004,
            Y = i < 4 ? i / 2 : .50 + (i % 3) * .006
        }).ToArray();
        // A ring around the center occupies the ordinary labels above, below and on each side.
        marks[4].Y = .38;
        marks[5].Y = .62;
        marks[6].X = .42;
        marks[7].X = .58;
        marks[8].Y = .32;
        marks[9].Y = .68;
        var map = new GameMapInfo
        {
            DisplayName = "河口", Preview = new MapPreview(6, 3, Enumerable.Repeat((byte)52, 54).ToArray()),
            Landmarks = marks,
            SpawnPoints = new[] { new MapWaypointMarker { Index = 3, NormX = .5, NormY = .5 } }
        };
        var view = new BattlefieldView { DataContext = new { SelectedMap = map } };
        var size = new Size(1920, 1080);
        Arrange(view, size);
        var terrain = VisibleParts(view).OfType<Image>().Single();
        Rect Bounds(FrameworkElement e) => new Rect(e.TranslatePoint(new Point(), terrain), e.RenderSize);
        var start = VisibleParts(view).OfType<Button>().Single(b => b.CommandParameter is 3);
        var viewport = new Rect(-26, -26, terrain.ActualWidth + 52, terrain.ActualHeight + 52);
        var outcomes = new System.Collections.Generic.List<string>();
        var labels = VisibleParts(view).OfType<ListBox>().FirstOrDefault(b => b.Items.Count == 24);
        int focused = 0;
        for (int n = -1; n < marks.Length; n++)
        {
            if (n >= 0)
            {
                if (labels == null) break;
                labels.SelectedIndex = n;
                Arrange(view, size);
            }
            var rows = VisibleParts(view).OfType<ContentPresenter>()
                .Where(e => e.Content is MapLandmark && e.Opacity > 0 && e.IsDescendantOf(terrain.Parent))
                .ToList();
            var rects = rows.Select(Bounds).ToList();
            if (rects.Any(r => !viewport.Contains(r))) outcomes.Add("标签超出地图框");
            if (rects.Any(r => r.IntersectsWith(Bounds(start)))) outcomes.Add("遮住出生点");
            if (rects.Where((r, i) => rects.Skip(i + 1).Any(r.IntersectsWith)).Any()) outcomes.Add("标签重叠");
            if (n == -1) outcomes.Add($"边角 {rows.Count(e => marks.Take(4).Contains(e.Content))}");
            if (n >= 0 && rows.Any(e => e.Content == marks[n])) focused++;
            if (n == 23 && rows.Any(e => e.Content == marks[n] && e.ActualHeight < 36)) outcomes.Add("长名称被截断");
        }
        outcomes.Add($"可定位 {focused}");
        File.WriteAllLines(Path.Combine(output, "CrowdedTerrain.txt"), outcomes.Distinct());
        Capture(view, Path.Combine(output, "CrowdedTerrain.png"));
    }
}
