using System.Windows;
using System.Windows.Controls;
using Cylearun.Core.Services;
using Cylearun.Launcher.Views;

namespace Cylearun.Launcher;

public partial class App
{
    private static SupportLog? Support { get; set; }

    private void StartSupportLog()
    {
        try
        {
            var version = typeof(App).Assembly.GetName().Version ?? new Version(0, 0);
            Support = SupportLog.ForCurrentUser(version);
            if (Support == null) return;
            DispatcherUnhandledException += (_, args) =>
            {
                if (!args.Handled) RecordFatalError(args.Exception);
                // Leave Handled untouched. A fatal error must still terminate the client.
            };
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.IsTerminating) RecordFatalError(args.ExceptionObject as Exception);
            };
            Support.Record(SupportEvent.LauncherStarted);
        }
        catch (Exception)
        {
            // Local support history is optional even if the user profile is inaccessible.
        }
    }

    private static void RecordFatalError(Exception? error)
    {
        try { Support?.Record(SupportEvent.LauncherCrashed, error); }
        catch (Exception) { /* Preserve the original failure. */ }
    }

    private void ShowSupportReminder(MainWindow window)
    {
        // Keep the dismissible notice on the home screen, below settings and other overlays.
        if (window.HomeViewControl.Content is Panel home && Support?.TryConsumeCrashNotice() == true)
            home.Children.Add(new SupportNotice());
    }
}
