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

namespace Cylearun.Render;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Usage: Cylearun.Render <output-directory>");
        Directory.CreateDirectory(args[0]);
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        // Initialize only the launcher's resource dictionary. No window, settings, network or game.
        var app = new Application();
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
            var row = new PlayerSlotRow
            {
                DataContext = new PlayerSlotViewModel(slot, i, _ => { }) { SupportsBotStyles = false }
            };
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
                row.DataContext = new PlayerSlotViewModel(slot, i, _ => { }) { SupportsBotStyles = true };
                Measure(row, path + ".style");
                CheckImages(row, "BotStyle", failures);
            }
        }
        File.WriteAllLines(Path.Combine(args[0], "ResourceFailures.txt"), failures);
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

    private static void Measure(PlayerSlotRow row, string path, Size? host = null)
    {
        row.Measure(host ?? new Size(double.PositiveInfinity, double.PositiveInfinity));
        row.Arrange(new Rect(host ?? row.DesiredSize));
        row.UpdateLayout();
        row.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);

        var parts = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var part in VisibleParts(row))
        {
            string id = AutomationProperties.GetAutomationId(part);
            if (string.IsNullOrEmpty(id)) continue;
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
