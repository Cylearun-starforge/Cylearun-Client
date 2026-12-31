using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cylearun.Core.Models;
using Cylearun.Launcher.Controls;
using Cylearun.Launcher.Infrastructure;
using Cylearun.Launcher.ViewModels;
using Cylearun.Launcher.Views;

namespace Cylearun.Render;

internal static partial class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Usage: Cylearun.Render <output-directory>");
        Directory.CreateDirectory(args[0]);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        // No main window, personal settings, external network or game. Room checks use loopback only.
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Cylearun.Launcher;component/Themes/TacticalTheme.xaml", UriKind.Relative)
        });
        FontService.RegisterCustomFonts();
        FontScaleService.ApplyScale(app.Resources, 100);

        var failures = new List<string>();
        foreach (string key in new[] { "FontTitleZh", "FontBodyZh", "FontEnMarske" })
        {
            var family = (FontFamily)app.Resources[key];
            if (!LoadsBundledFace(family))
                failures.Add($"Bundled font unavailable: {key}");
        }

        var slots = new[]
        {
            new PlayerSlot { State = SlotState.Human, IsHost = true, Username = "用户名test",
                Team = PlayerTeam.A, FactionId = "fue", SpawnLocation = 1, ColorIndex = 5 },
            new PlayerSlot { State = SlotState.Bot, Difficulty = BotDifficulty.Hard,
                Team = PlayerTeam.B, FactionId = "allied", SpawnLocation = 2, ColorIndex = 1 },
            new PlayerSlot { State = SlotState.Empty }
        };
        for (int i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            var skirmish = new PlayerSlotViewModel(slot, i, _ => { }) { IsSkirmish = true };
            var row = new PlayerSlotRow { DataContext = skirmish };
            string path = Path.Combine(args[0], $"PlayerSlotRow.{slot.State}");
            Measure(row, path);
            CheckImages(row, slot.State.ToString(), failures);
            if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                Capture(row, path + ".png");

            foreach (int width in new[] { 540, 400, 1024 })
            {
                row.Width = width;
                Measure(row, $"{path}.{width}");
            }

            row.Width = double.NaN;
            Measure(row, path + ".host", new Size(400, 200));
            if (slot.State == SlotState.Bot)
            {
                var roomBot = new PlayerSlot { State = SlotState.Bot };
                row.DataContext = new PlayerSlotViewModel(roomBot, i, _ => { });
                Measure(row, path + ".style");
                CheckImages(row, "BotStyle", failures);
                RecordAvatarClicks(row, path + ".style");
                row.DataContext = skirmish;
            }
            RecordAvatarClicks(row, path);
        }
        File.WriteAllLines(Path.Combine(args[0], "ResourceFailures.txt"), failures);
        InspectPlayerSlots(args[0]);
        InspectNetworkProfiles(args[0]);
#if DEBUG || DEVELOPER
        InspectDeveloperDiagnostics(args[0]);
#endif
        InspectLightConeFactions(args[0]);
        InspectMapModes(args[0]);
        InspectMapPreview(args[0]);
        InspectBattlefield(args[0]);
        InspectMandatoryUpdate(args[0]);
        InspectProfile(args[0]);
        InspectSupportReport(args[0]);
        InspectResourcePack(args[0]);
        InspectGameSettings(args[0]);
    }

    private static void InspectMapPreview(string output)
    {
        const string coverPath = "DefaultMaps/围困之都.png";
        var cover = AssetManager.LoadImage(coverPath) ?? throw new FileNotFoundException(coverPath);
        var view = new SkirmishView();
        var map = new GameMapInfo { DisplayName = "围困之都", CoverImagePath = coverPath };
        view.DataContext = new { SelectedMap = map, IsMapSelectOpen = false, IsSatelliteOpen = false, IsSideSelectOpen = false };
        Arrange(view);
        var parts = VisibleParts(view).ToList();
        var image = parts.OfType<Image>().Single(x => x.Source == cover);
        var bounds = image.TransformToAncestor(view).TransformBounds(new Rect(image.RenderSize));
        var preview = new
        {
            bounds.X, bounds.Y, bounds.Width, bounds.Height,
            Titles = parts.OfType<TextBlock>().Count(x => x.Text == map.DisplayName),
            Counts = parts.OfType<TextBlock>().Count(x => x.Text == map.PlayerRangeLabel)
        };
        File.WriteAllText(Path.Combine(output, "MapPreview.json"), JsonSerializer.Serialize(preview));

        // Exercise selection with the same cover in the grid and the details panel.
        var browser = new MainViewModel(offline: true);
        browser.AllMaps.Clear();
        browser.AllMaps.Add(map);
        browser.SelectedMap = map;
        browser.IsMapSelectOpen = true;
        view.DataContext = browser;
        Arrange(view);
        var sizes = VisibleParts(view).OfType<Image>().Where(x => x.Source == cover)
            .Select(x => x.TransformToAncestor(view).TransformBounds(new Rect(x.RenderSize)))
            .OrderBy(box => box.Width).Select(box => new { box.Width, box.Height });
        File.WriteAllText(Path.Combine(output, "MapSelector.json"), JsonSerializer.Serialize(sizes));
        browser.Shutdown();

        var noImage = new GameMapInfo { DisplayName = "无图战区", CoverImagePath = "DefaultMaps/missing.png" };
        view.DataContext = new { SelectedMap = noImage, IsMapSelectOpen = false, IsSatelliteOpen = false, IsSideSelectOpen = false };
        Arrange(view);
        File.WriteAllLines(Path.Combine(output, "MissingCover.txt"),
            VisibleParts(view).OfType<TextBlock>().Select(t => t.Text));
    }

    private static bool LoadsBundledFace(FontFamily family)
    {
        // Resolve the primary face alone so a system fallback cannot hide a missing file.
        if (family.BaseUri == null) return false;
        var primary = new FontFamily(family.BaseUri, family.Source.Split(',')[0]);
        var face = new Typeface(primary, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return face.TryGetGlyphTypeface(out var glyph) && family.BaseUri.IsBaseOf(glyph.FontUri);
    }

    private static void CheckImages(PlayerSlotRow row, string state, List<string> failures)
    {
        foreach (var image in VisibleParts(row).OfType<Image>())
        {
            if (image.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 }) continue;
            var binding = image.GetBindingExpression(Image.SourceProperty)?.ParentBinding;
            failures.Add($"{state}: missing image {binding?.Source ?? binding?.Path?.Path}");
        }
    }

    private static void Measure(PlayerSlotRow row, string path, Size? host = null, bool includeText = false)
    {
        Arrange(row, host);

        var parts = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var part in VisibleParts(row))
        {
            string id = AutomationProperties.GetAutomationId(part);
            if (string.IsNullOrEmpty(id) || (!includeText && part is TextBlock)) continue;
            var box = part.TransformToAncestor(row).TransformBounds(new Rect(part.RenderSize));
            parts.Add(id, new
            {
                X = Math.Round(box.X, 5), Y = Math.Round(box.Y, 5),
                Width = Math.Round(box.Width, 5), Height = Math.Round(box.Height, 5)
            });
        }
        var layout = new { Width = row.ActualWidth, Height = row.ActualHeight, Parts = parts };
        File.WriteAllText(path + ".json", JsonSerializer.Serialize(layout, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Arrange(FrameworkElement element, Size? host = null)
    {
        element.Measure(host ?? new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(host ?? element.DesiredSize));
        element.UpdateLayout();
        element.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
    }

    // An offscreen control has no PresentationSource, so IsVisible is always false.
    private static IEnumerable<FrameworkElement> VisibleParts(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is UIElement { Visibility: not Visibility.Visible }) continue;
            if (child is FrameworkElement part) yield return part;
            foreach (var nested in VisibleParts(child)) yield return nested;
        }
    }

    private static void Capture(FrameworkElement element, string path)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),
            (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
