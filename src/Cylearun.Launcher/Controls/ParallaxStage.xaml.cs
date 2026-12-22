using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Cylearun.Launcher.Infrastructure;

namespace Cylearun.Launcher.Controls;

public partial class ParallaxStage : UserControl
{
    public static readonly DependencyProperty BackLayerPathProperty =
        DependencyProperty.Register(nameof(BackLayerPath), typeof(string), typeof(ParallaxStage),
            new PropertyMetadata(string.Empty, (d, e) => ((ParallaxStage)d).BackImage.Source = AssetManager.LoadImage(e.NewValue as string)));

    public static readonly DependencyProperty MidLayerPathProperty =
        DependencyProperty.Register(nameof(MidLayerPath), typeof(string), typeof(ParallaxStage),
            new PropertyMetadata(string.Empty, (d, e) => ((ParallaxStage)d).MidImage.Source = AssetManager.LoadImage(e.NewValue as string)));

    public static readonly DependencyProperty TopLayerPathProperty =
        DependencyProperty.Register(nameof(TopLayerPath), typeof(string), typeof(ParallaxStage),
            new PropertyMetadata(string.Empty, (d, e) => ((ParallaxStage)d).TopImage.Source = AssetManager.LoadImage(e.NewValue as string)));

    public static readonly DependencyProperty TintBrushProperty =
        DependencyProperty.Register(nameof(TintBrush), typeof(Brush), typeof(ParallaxStage),
            new PropertyMetadata(Brushes.Transparent, (d, e) => ((ParallaxStage)d).TintOverlay.Fill = e.NewValue as Brush ?? Brushes.Transparent));

    public static readonly DependencyProperty MidOpacityProperty =
        DependencyProperty.Register(nameof(MidOpacity), typeof(double), typeof(ParallaxStage),
            new PropertyMetadata(1.0, (d, e) => ((ParallaxStage)d).MidImage.Opacity = (double)e.NewValue));

    public static readonly DependencyProperty TopOpacityProperty =
        DependencyProperty.Register(nameof(TopOpacity), typeof(double), typeof(ParallaxStage),
            new PropertyMetadata(1.0, (d, e) => ((ParallaxStage)d).TopImage.Opacity = (double)e.NewValue));

    public static readonly DependencyProperty ParallaxEnabledProperty =
        DependencyProperty.Register(nameof(ParallaxEnabled), typeof(bool), typeof(ParallaxStage),
            new PropertyMetadata(true));

    public string BackLayerPath { get => (string)GetValue(BackLayerPathProperty); set => SetValue(BackLayerPathProperty, value); }
    public string MidLayerPath { get => (string)GetValue(MidLayerPathProperty); set => SetValue(MidLayerPathProperty, value); }
    public string TopLayerPath { get => (string)GetValue(TopLayerPathProperty); set => SetValue(TopLayerPathProperty, value); }
    public Brush TintBrush { get => (Brush)GetValue(TintBrushProperty); set => SetValue(TintBrushProperty, value); }
    public double MidOpacity { get => (double)GetValue(MidOpacityProperty); set => SetValue(MidOpacityProperty, value); }
    public double TopOpacity { get => (double)GetValue(TopOpacityProperty); set => SetValue(TopOpacityProperty, value); }
    public bool ParallaxEnabled { get => (bool)GetValue(ParallaxEnabledProperty); set => SetValue(ParallaxEnabledProperty, value); }

    private double _targetX;
    private double _targetY;
    private double _currentX;
    private double _currentY;
    private bool _subscribed;

    public ParallaxStage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void UpdatePointerNormalized(double nx, double ny)
    {
        _targetX = Math.Clamp(nx, -1.0, 1.0);
        _targetY = Math.Clamp(ny, -1.0, 1.0);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed)
        {
            CompositionTarget.Rendering += OnRenderFrame;
            _subscribed = true;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed)
        {
            CompositionTarget.Rendering -= OnRenderFrame;
            _subscribed = false;
        }
    }

    private void OnRenderFrame(object? sender, EventArgs e)
    {
        if (!ParallaxEnabled || !IsVisible)
            return;

        var win = Window.GetWindow(this);
        if (win != null && win.IsActive)
        {
            var pt = System.Windows.Input.Mouse.GetPosition(win);
            if (win.ActualWidth > 1 && win.ActualHeight > 1)
            {
                _targetX = Math.Clamp((pt.X / win.ActualWidth) * 2.0 - 1.0, -1.0, 1.0);
                _targetY = Math.Clamp((pt.Y / win.ActualHeight) * 2.0 - 1.0, -1.0, 1.0);
            }
        }

        _currentX += (_targetX - _currentX) * 0.08;
        _currentY += (_targetY - _currentY) * 0.08;

        BackShift.X = -_currentX * 14.0;
        BackShift.Y = -_currentY * 14.0;
        MidShift.X = -_currentX * 32.0;
        MidShift.Y = -_currentY * 26.0;
        TopShift.X = -_currentX * 10.0;
        TopShift.Y = -_currentY * 10.0;
    }
}
