using System.Windows;
using Cylearun.Core.Services;

namespace Cylearun.Support;

internal static class Program
{
    // Do not initialize the launcher, read player settings, or consume its crash reminder.
    [STAThread]
    private static int Main()
    {
        var app = new Application();
        var log = SupportLog.ForCurrentUser(typeof(Program).Assembly.GetName().Version ?? new Version(0, 0));
        return app.Run(new SupportWindow(log?.CaptureReport()));
    }
}
