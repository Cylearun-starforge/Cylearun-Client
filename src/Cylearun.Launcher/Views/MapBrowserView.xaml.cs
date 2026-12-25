using System.Windows;
using System.Windows.Controls;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class MapBrowserView : UserControl
{
    public MapBrowserView() => InitializeComponent();

    private void OnCloseMapSelectClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsMapSelectOpen = false;
    }

    private void OnOfficialMapsTab(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.ShowUnofficialMaps = false;
    }

    private void OnUnofficialMapsTab(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.ShowUnofficialMaps = true;
    }

    private void ToggleFavorite(object sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.ToggleMapFavorite();
    private void PickRandomMap(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.PickRandomMap();
        if (vm.MapBrowserSelected != null) MapResults.ScrollIntoView(vm.MapBrowserSelected);
    }

    private void ResetFilters(object sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.ResetMapFilter();
    private void RefreshCustomMaps(object sender, RoutedEventArgs e) => (DataContext as MainViewModel)?.RefreshCustomMaps();
}
