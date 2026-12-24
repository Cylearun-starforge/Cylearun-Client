using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cylearun.Core.Models;
using Cylearun.Launcher.ViewModels;

namespace Cylearun.Launcher.Views;

public partial class BattlefieldView : UserControl
{
    public BattlefieldView() => InitializeComponent();

    private void RefreshIntelligence(object sender, RoutedEventArgs e) =>
        (DataContext as MainViewModel)?.RefreshIntelligence();

    private void CloseIntelligence(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.IsSatelliteOpen = false;
    }
}

public sealed class TerrainImageConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not MapPreview preview) return null;
        var bitmap = BitmapSource.Create(preview.Width, preview.Height, 96, 96, PixelFormats.Rgb24, null,
            preview.Rgb, preview.Width * 3);
        bitmap.Freeze();
        return bitmap;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class MapPinsPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement item in InternalChildren) item.Measure(availableSize);
        return new Size();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (FrameworkElement item in InternalChildren)
        {
            if (item.DataContext is not MapWaypointMarker start) continue;
            var s = item.DesiredSize;
            item.Arrange(new Rect(new Point(start.NormX * finalSize.Width - s.Width / 2,
                start.NormY * finalSize.Height - s.Height / 2), s));
        }
        return finalSize;
    }
}
