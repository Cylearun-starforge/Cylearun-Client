using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Cylearun.Core.Models;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public sealed class NormToCanvasConverter : IValueConverter
{
    public double Span { get; set; } = 1000.0;
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is double d ? d * Span : 0.0;
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public partial class SkirmishView : UserControl
{
    public SkirmishView()
    {
        Resources["ScaleCanvasX"] = new NormToCanvasConverter { Span = 1464.0 };
        Resources["ScaleCanvasY"] = new NormToCanvasConverter { Span = 688.0 };
        InitializeComponent();
    }

    private void OnOpenMapSelectClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsMapSelectOpen = true;
    }

    private void OnCloseMapSelectClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsMapSelectOpen = false;
    }

    private void OnOpenSatelliteClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsSatelliteOpen = true;
    }

    private void OnCloseSatelliteClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsSatelliteOpen = false;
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

    private void OnMapCardClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is FrameworkElement fe && fe.Tag is GameMapInfo map)
        {
            vm.MapBrowserSelected = map;
        }
    }
}
