using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class SkirmishView : UserControl
{
    public SkirmishView() => InitializeComponent();

    private void OnOpenMapSelectClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.ResetMapFilter();
            vm.IsMapSelectOpen = true;
        }
    }

    private void OnOpenSatelliteClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsSatelliteOpen = true;
    }

    private void OnModeClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.IsModeSelectOpen = !vm.IsModeSelectOpen;
    }

    private void ChooseMode(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.ChooseMode((sender as Button)?.DataContext is MainViewModel.ModeCard card ? card.Id : vm.OptGameMode);
    }
}
