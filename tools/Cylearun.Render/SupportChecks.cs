using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Cylearun.Core.Services;
using Cylearun.Support;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectSupportReport(string output)
    {
        string folder = Directory.CreateDirectory(Path.Combine(output, "SupportFixture", Guid.NewGuid().ToString("N"))).FullName;
        var attempts = new SupportLog(Path.Combine(folder, Guid.NewGuid().ToString("N")), "0.5.0-dev.1", "developer");
        var vm = new MainViewModel(offline: true, support: attempts,
            settingsService: new SettingsService(Path.Combine(folder, "settings.toml"), folder));
        try
        {
            vm.Settings.GameDirectory = "";
            vm.StartSkirmishCommand.Execute(null);
            File.WriteAllText(Path.Combine(output, "FailedMatch.txt"), attempts.CaptureReport().Text);
            var custom = Directory.CreateDirectory(Path.Combine(folder, "Maps", "Custom"));
            foreach (int waypoint in new[] { 234, 235 })
                File.WriteAllText(Path.Combine(custom.FullName, $"private-{waypoint}.map"),
                    $"[Basic]\nMultiplayerOnly=1\nGameMode=standard\n[Header]\nWaypoint1=259,82\nWaypoint2={waypoint},56");
            foreach (var map in new MapCatalogService().LoadCustomMaps(folder))
            {
                vm.SelectedMap = map;
                vm.StartSkirmishCommand.Execute(null);
            }
            File.WriteAllText(Path.Combine(output, "FailedCustomMaps.txt"), attempts.CaptureReport().Text);
        }
        finally { vm.Shutdown(); }
        string current = Path.Combine(folder, "current.log");
        var log = new SupportLog(folder, new Version(0, 3, 0));
        var result = new List<string>();
        void Inspect(string state, string[]? rows = null)
        {
            if (rows != null) File.WriteAllLines(current, rows);
            var window = new SupportWindow(log.CaptureReport());
            var root = (FrameworkElement)window.Content;
            Arrange(root, state == "StructuredReport" ? new Size(960, 630) : new Size(820, 530));
            var text = (TextBox)window.FindName("ReportText");
            var save = (Button)window.FindName("SaveReport");
            var summary = (TextBlock)window.FindName("Incident");
            if (state == "StructuredReport")
                File.WriteAllText(Path.Combine(output, "MatchInfo.txt"), ((TextBlock)window.FindName("MatchInfo")).Text);
            result.Add($"{state} {summary.Text} / 只读 {text.IsReadOnly} / 可保存 {save.IsEnabled}");
            File.WriteAllText(Path.Combine(output, state + ".txt"), text.Text);
            Capture(root, Path.Combine(output, state + ".png"));
            window.Close();
        }

        Inspect("LauncherReport", new[]
        {
            "2026-12-23T16:21:40.500Z 0.3.0 LauncherStarted",
            "2026-12-23T16:22:20.300Z 0.3.0 GameStarted",
            "2026-12-23T16:28:21.900Z 0.3.0 GameCrashedDuringShutdown",
            "2026-12-23T16:30:12.000Z 0.3.0 LauncherCrashed InvalidOperationException 0x80131509 Launcher!06000011+00000002",
            "private player data",
            "2026-12-23T16:31:20.100Z 0.3.0 LauncherStarted"
        });
        Inspect("EngineReport", new[] { "2026-12-23T16:28:21.900Z 0.3.0 GameCrashedDuringShutdown" });
        Inspect("EmptyReport", new[] { "chat=private", "2026-12-23T16:30:00.000Z 0.3.0 PlayerJoined" });
        File.WriteAllText(current, "2026-12-23T16:31:20.100Z 0.3.0 LauncherExited");
        var game = Directory.CreateDirectory(Path.Combine(folder, "LightCone")).FullName;
        File.WriteAllText(Path.Combine(game, "version"), "[DTA]\nVersion=v0.4.2.01.Develop");
        log = new SupportLog(folder, "0.5.0-dev.1", "developer") { GameDirectory = game };
        var session = log.BeginMatch(new MatchDiagnostics(true, MatchKind.Multiplayer,
            "围困之都", "siege", "标准对决-传统", new[] { "Nova", "Orion" }, "#lc1842", "上海一号", 3, 38))!;
        session.Started("12ae9564c023602aeaa06d3e7dd4c8e2d0e6abe0", new string('b', 64));
        session.Conclude(new MatchConclusion(SkirmishOutcome.Crashed, TimeSpan.FromSeconds(94), SawCompletion: null,
            ExitFrame: 1128, SilentShutdownFault: false, MatchResult: null, CrashSummary: "0x006847A2 gamemd.exe+0x2847A2"));
        session.ReturnToRoom(false, new IOException($@"读取 {game}\Maps\siege.map 失败，无法写入 C:\Users\Alice\Cache\room.ini。 roomPassword=hidden"));
        Inspect("StructuredReport");
        File.WriteAllLines(Path.Combine(output, "SupportActions.txt"), result);
    }
}
