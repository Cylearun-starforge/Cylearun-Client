using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Cylearun.Core.Services;
using Cylearun.Support;

namespace Cylearun.Render;

internal static partial class Program
{
    private static void InspectSupportReport(string output)
    {
        string folder = Directory.CreateDirectory(Path.Combine(output, "SupportFixture")).FullName;
        string current = Path.Combine(folder, "current.log");
        var log = new SupportLog(folder, new Version(0, 3, 0));
        var result = new List<string>();
        void Inspect(string state, string[] rows)
        {
            File.WriteAllLines(current, rows);
            var window = new SupportWindow(log.CaptureReport());
            var root = (FrameworkElement)window.Content;
            Arrange(root, new Size(820, 530));
            var text = (TextBox)window.FindName("ReportText");
            var save = (Button)window.FindName("SaveReport");
            var summary = (TextBlock)window.FindName("Incident");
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
        File.WriteAllLines(Path.Combine(output, "SupportActions.txt"), result);
    }
}
