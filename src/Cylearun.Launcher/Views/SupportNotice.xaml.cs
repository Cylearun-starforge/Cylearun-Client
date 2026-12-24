using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.ViewModels;
using Cylearun.Support;

namespace Cylearun.Launcher.Views;

public partial class SupportNotice : UserControl
{
    public SupportNotice() => InitializeComponent();

    private void OnDismiss(object sender, RoutedEventArgs e) => Visibility = Visibility.Collapsed;

    private void OnExport(object sender, RoutedEventArgs e)
    {
        if (ShowReport(this)) Visibility = Visibility.Collapsed;
    }

    internal static bool ShowReport(FrameworkElement source)
    {
        var dialog = new SupportWindow((source.DataContext as MainViewModel)?.LocalSupport?.CaptureReport())
        {
            Owner = Window.GetWindow(source),
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.ShowDialog();
        return dialog.Exported;
    }
}
