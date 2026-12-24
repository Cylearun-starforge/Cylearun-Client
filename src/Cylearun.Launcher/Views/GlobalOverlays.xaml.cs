using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class GlobalOverlays : UserControl
{
    public GlobalOverlays()
    {
        InitializeComponent();
    }

    private void OnExportSupportLog(object sender, RoutedEventArgs e) => SupportNotice.ShowReport(this);
    private void OnRefreshSaves(object sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.RefreshSaveGames();

    private void OnCloseAllClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.CloseAllOverlays();
    }
}
