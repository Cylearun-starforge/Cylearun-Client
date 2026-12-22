using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class ModHubView : UserControl
{
    public ModHubView()
    {
        InitializeComponent();
    }

    private void OnOpenMatrixClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsPlayGroupMatrixOpen = true;
    }

    private void OnCloseMatrixClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsPlayGroupMatrixOpen = false;
    }
}
