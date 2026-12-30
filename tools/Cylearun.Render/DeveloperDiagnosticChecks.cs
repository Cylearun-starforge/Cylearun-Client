#if DEBUG || DEVELOPER
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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
        Directory.CreateDirectory(Path.Combine(game, "INI", "Map Code"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Game Options"));
        Directory.CreateDirectory(Path.Combine(game, "INI", "Custom"));

        File.WriteAllText(Path.Combine(game, "ruleslc.ini"), "[#include]");
        string mapPath = Path.Combine(game, "Maps", "Battle", "冷战.map");
        File.WriteAllText(mapPath,
            "[Header]\r\nWaypoint1=10,10\r\nWaypoint2=40,40\r\n[Lighting]\r\nAmbient=1.000000\r\n");
        File.WriteAllText(Path.Combine(game, "INI", "LightConeMaps.ini"),
            "[MultiMaps]\r\n1=Maps\\Battle\\冷战\r\n[Maps\\Battle\\冷战]\r\nGameModes=NightOps\r\n" +
            "[NightOps]\r\nUIName=极夜行动\r\nMapCodeIniName=NightOps.ini\r\n");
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

        Directory.CreateDirectory(Path.Combine(root, "Game"));
        string legacy = Path.Combine(root, "settings.json");
        File.WriteAllText(legacy, "{\"username\":\"ModUser\",\"launchMethod\":4," +
            "\"customExecutable\":\"DebugOnly.exe\",\"customArguments\":\"-dev\"}");

        var vm = new MainViewModel(offline: true, settingsService: new SettingsService(legacy, root));
        try
        {
            var command = new YrGameLauncherService().ResolveSkirmishCommand(vm.Settings);
            File.WriteAllLines(Path.Combine(output, "ModStartup.txt"), new[]
            {
                vm.Username, Path.GetFileName(command.ExecutablePath), command.Arguments
            });

            IDiagnosticsHost host = vm;
            host.ApplyGameDirectoryOverride(game);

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

            // Tab 1: Rule Overlays
            tabs.SelectedIndex = 1;
            Arrange(view, new Size(window.Width, window.Height));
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

            // Tab 2: Rule-Source Query (exercise real UI inputs + Query button + rendered TextBlocks)
            tabs.SelectedIndex = 2;
            Arrange(view, new Size(window.Width, window.Height));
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

            // Tab 3: Spawn / Map & Save preview (including export button gating when source map disappears)
            tabs.SelectedIndex = 3;
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            var previewBox = VisibleParts(view).OfType<TextBox>().Single(t => t.IsReadOnly);
            bool hasSpawnSettings = previewBox.Text.Contains("[Settings]", StringComparison.Ordinal);

            var radios = VisibleParts(view).OfType<RadioButton>().ToArray();
            radios.Single(r => r.Content?.ToString()?.Contains("spawnmap.ini") == true).IsChecked = true;
            Arrange(view, new Size(window.Width, window.Height));
            var exportBtn = VisibleParts(view).OfType<Button>().Single(b => b.Content is "导出当前预览");
            bool validExportEnabled = exportBtn.IsEnabled;
            bool hasConYard = previewBox.Text.Contains("StartInMultiplayer.WithConst=yes", StringComparison.Ordinal);
            bool hasExtraLight = previewBox.Text.Contains("Ambient=0.200000", StringComparison.Ordinal);

            File.WriteAllBytes(mapPath, Array.Empty<byte>());
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            bool truncatedMapExportDisabled = !exportBtn.IsEnabled;

            File.Delete(mapPath);
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            bool missingMapExportDisabled = !exportBtn.IsEnabled;

            // Tab 5: Polygon Wireframe
            tabs.SelectedIndex = 5;
            Arrange(view, new Size(window.Width, window.Height));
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
