#if DEVELOPER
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
        Directory.CreateDirectory(Path.Combine(root, "Game"));
        string legacy = Path.Combine(root, "settings.json");
        File.WriteAllText(legacy, "{\"username\":\"ModUser\",\"launchMethod\":4," +
            "\"customExecutable\":\"DebugOnly.exe\",\"customArguments\":\"-dev\"}");
        var vm = new MainViewModel(offline: true, settingsService: new SettingsService(legacy, root));
        try
        {
            var command = new YrGameLauncherService().ResolveLaunchCommand(vm.Settings.GameDirectory, vm.Settings);
            File.WriteAllLines(Path.Combine(output, "ModStartup.txt"), new[]
            {
                vm.Username, Path.GetFileName(command.ExecutablePath), command.Arguments
            });
            string log = Path.Combine(output, "ModDiagnostics.txt");
            IDiagnosticsHost host = vm;
            vm.SelectedMap = new GameMapInfo
            {
                DisplayName = "围困之都", MaxPlayers = 4,
                SpawnPoints = Enumerable.Range(1, 4).Select(i => new MapWaypointMarker { Index = i }).ToList()
            };
            var window = new DiagnosticsWindow(host);
            var view = (FrameworkElement)window.Content;
            Arrange(view, new Size(window.Width, window.Height));
            var parts = VisibleParts(view).ToList();
            var text = parts.OfType<TextBox>().ToArray();
            var outlines = parts.OfType<CheckBox>().SingleOrDefault();
            if (outlines != null) outlines.IsChecked = true;
            File.WriteAllLines(log, new[]
            {
                window.Title,
                $"只读预览 {text.All(t => t.IsReadOnly) && text.Any(t => t.Text.Contains("[Settings]"))}",
                $"热区轮廓 {host.ShowPolygonWireframes}",
                string.Join(",", parts.OfType<Button>().Select(b => b.Content)),
                string.Join(",", typeof(IDiagnosticsHost).GetMethods().Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal))
            });
            Arrange(view, new Size(window.Width, window.Height));
            if (Environment.GetEnvironmentVariable("CYLEARUN_VERIFY_PNG") == "1")
                Capture(view, Path.Combine(output, "ModDiagnostics.png"));
            host.ShowPolygonWireframes = false;
            window.Close();
        }
        finally { vm.Shutdown(); }
    }
}
#endif
