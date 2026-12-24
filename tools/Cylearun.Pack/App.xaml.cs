using System;
using System.Windows;

namespace Cylearun.Pack;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string? package = e.Args.Length == 1 && e.Args[0].EndsWith(".cypak", StringComparison.OrdinalIgnoreCase)
            ? e.Args[0] : null;
        new PackWindow(package).Show();
    }
}
