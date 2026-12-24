using System.Windows;
using Cylearun.Core;

namespace Cylearun.MapEditor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        EncodingInitializer.EnsureRegistered();
        var editor = new EditorWindow();
        editor.Show();
        if (e.Args.Length == 1) editor.OpenMap(e.Args[0]);
    }
}
