#if DEBUG || DEVELOPER
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Cylearun.Core.Models;
using Cylearun.Core.Services;
using Cylearun.Diagnostics;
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
        File.WriteAllText(Path.Combine(game, "Maps", "Battle", "冷战.map"),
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

            // Tab 3: Spawn / Map & Save preview
            tabs.SelectedIndex = 3;
            window.RefreshPreview();
            Arrange(view, new Size(window.Width, window.Height));
            var previewBox = VisibleParts(view).OfType<TextBox>().Single(t => t.IsReadOnly);
            bool hasSpawnSettings = previewBox.Text.Contains("[Settings]", StringComparison.Ordinal);

            var radios = VisibleParts(view).OfType<RadioButton>().ToArray();
            radios.Single(r => r.Content?.ToString()?.Contains("spawnmap.ini") == true).IsChecked = true;
            Arrange(view, new Size(window.Width, window.Height));
            bool hasConYard = previewBox.Text.Contains("StartInMultiplayer.WithConst=yes", StringComparison.Ordinal);
            bool hasExtraLight = previewBox.Text.Contains("Ambient=0.200000", StringComparison.Ordinal);

            // Tab 2: Rule-Source Query
            tabs.SelectedIndex = 2;
            window.ExecuteRuleQuery();
            Arrange(view, new Size(window.Width, window.Height));
            var trace = host.QueryCurrentRuleSource("Lighting", "Ambient");
            string mapAfter = trace.Layers.First(l => l.Kind == RuleLayerKind.Map).ValueAfter ?? "";
            string modeAfter = trace.Layers.First(l => l.Kind == RuleLayerKind.Mode).ValueAfter ?? "";
            string finalAfter = trace.FinalValue ?? "";

            // Tab 5: Polygon Wireframe
            tabs.SelectedIndex = 5;
            Arrange(view, new Size(window.Width, window.Height));
            var wireframeCheck = VisibleParts(view).OfType<CheckBox>().Single();
            wireframeCheck.IsChecked = true;
            bool wireframeEnabled = host.ShowPolygonWireframes;

            File.WriteAllLines(Path.Combine(output, "ModDiagnostics.txt"), new[]
            {
                $"Tabs {tabHeaders}",
                $"Overlays {scannedLabels}",
                $"CustomAdded {custom.RelativePath}",
                $"SpawnIni [Settings] {hasSpawnSettings}",
                $"SpawnMap {(hasConYard ? "StartInMultiplayer.WithConst=yes" : "missing")} {(hasExtraLight ? "Ambient=0.200000" : "missing")}",
                $"RuleHashChanged {overlayHash != baseHash}",
                $"RuleSource {mapAfter}->{modeAfter}->{finalAfter}",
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
