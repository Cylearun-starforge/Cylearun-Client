using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Cylearun.Launcher.Infrastructure;

namespace Cylearun.Launcher.Controls;

/// <summary>
/// Foundational irregular/beveled Polygon Control that performs true pixel-alpha hit-testing
/// against either its ImageSource or an explicit MaskSourcePath (up to 256x256 alpha grid).
/// Its template marks visual children IsHitTestVisible="False" so transparent corners never
/// claim rectangular cursor/hover/click hits.
/// </summary>
public class AlphaImageButton : Button
{
#if DEBUG || DEVELOPER
    public static bool ShowDebugWireframe { get; private set; }
    public static event EventHandler? DebugWireframeChanged;

    public static void SetDebugWireframeVisible(bool visible)
    {
        if (ShowDebugWireframe == visible) return;
        ShowDebugWireframe = visible;
        DebugWireframeChanged?.Invoke(null, EventArgs.Empty);
    }
#endif

    public static readonly DependencyProperty ImageSourcePathProperty =
        DependencyProperty.Register(nameof(ImageSourcePath), typeof(string), typeof(AlphaImageButton),
            new PropertyMetadata(string.Empty, OnImageSourcePathChanged));

    public static readonly DependencyProperty MaskSourcePathProperty =
        DependencyProperty.Register(nameof(MaskSourcePath), typeof(string), typeof(AlphaImageButton),
            new PropertyMetadata(string.Empty, OnMaskSourcePathChanged));

    public static readonly DependencyProperty ImageSourceProperty =
        DependencyProperty.Register(nameof(ImageSource), typeof(BitmapSource), typeof(AlphaImageButton),
            new PropertyMetadata(null, OnImageSourceChanged));

    public static readonly DependencyProperty AlphaThresholdProperty =
        DependencyProperty.Register(nameof(AlphaThreshold), typeof(byte), typeof(AlphaImageButton),
            new PropertyMetadata((byte)24));

    public static readonly DependencyProperty ImageStretchProperty =
        DependencyProperty.Register(nameof(ImageStretch), typeof(Stretch), typeof(AlphaImageButton),
            new PropertyMetadata(Stretch.Fill));

    public static readonly DependencyProperty EnableAlphaHitTestProperty =
        DependencyProperty.Register(nameof(EnableAlphaHitTest), typeof(bool), typeof(AlphaImageButton),
            new PropertyMetadata(true));

    public static readonly DependencyProperty HoverGlowColorProperty =
        DependencyProperty.Register(nameof(HoverGlowColor), typeof(Color), typeof(AlphaImageButton),
            new PropertyMetadata(Color.FromRgb(0x39, 0xBE, 0xF1)));

    public static readonly DependencyProperty EnableHoverAnimationProperty =
        DependencyProperty.Register(nameof(EnableHoverAnimation), typeof(bool), typeof(AlphaImageButton),
            new PropertyMetadata(true));

    public string ImageSourcePath
    {
        get => (string)GetValue(ImageSourcePathProperty);
        set => SetValue(ImageSourcePathProperty, value);
    }

    public string MaskSourcePath
    {
        get => (string)GetValue(MaskSourcePathProperty);
        set => SetValue(MaskSourcePathProperty, value);
    }

    public BitmapSource? ImageSource
    {
        get => (BitmapSource?)GetValue(ImageSourceProperty);
        set => SetValue(ImageSourceProperty, value);
    }

    public byte AlphaThreshold
    {
        get => (byte)GetValue(AlphaThresholdProperty);
        set => SetValue(AlphaThresholdProperty, value);
    }

    public Stretch ImageStretch
    {
        get => (Stretch)GetValue(ImageStretchProperty);
        set => SetValue(ImageStretchProperty, value);
    }

    public bool EnableAlphaHitTest
    {
        get => (bool)GetValue(EnableAlphaHitTestProperty);
        set => SetValue(EnableAlphaHitTestProperty, value);
    }

    public Color HoverGlowColor
    {
        get => (Color)GetValue(HoverGlowColorProperty);
        set => SetValue(HoverGlowColorProperty, value);
    }

    public bool EnableHoverAnimation
    {
        get => (bool)GetValue(EnableHoverAnimationProperty);
        set => SetValue(EnableHoverAnimationProperty, value);
    }

    private byte[]? _alphaMask;
    private int _maskWidth;
    private int _maskHeight;
    private readonly ScaleTransform _scale = new(1.0, 1.0);
    private readonly DropShadowEffect _glow;

    public AlphaImageButton()
    {
        Cursor = Cursors.Hand;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        Focusable = false;
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _scale;
        _glow = new DropShadowEffect
        {
            Color = HoverGlowColor,
            BlurRadius = 18,
            ShadowDepth = 0,
            Opacity = 0.0
        };
        Effect = _glow;

        MouseEnter += (_, _) => AnimateHover(true);
        MouseLeave += (_, _) => AnimateHover(false);
        PreviewMouseLeftButtonDown += (_, _) => AnimatePress(true);
        PreviewMouseLeftButtonUp += (_, _) => AnimatePress(false);

#if DEBUG || DEVELOPER
        Loaded += (_, _) => DebugWireframeChanged += OnDebugWireframeChanged;
        Unloaded += (_, _) => DebugWireframeChanged -= OnDebugWireframeChanged;
#endif
    }

#if DEBUG || DEVELOPER
    private void OnDebugWireframeChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(new Action(InvalidateVisual));
#endif

    private static void OnImageSourcePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AlphaImageButton btn && e.NewValue is string path)
        {
            btn.ImageSource = string.IsNullOrWhiteSpace(path) ? null : AssetManager.LoadImage(path);
        }
    }

    private static void OnMaskSourcePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AlphaImageButton btn && e.NewValue is string path)
        {
            if (!string.IsNullOrWhiteSpace(path))
                btn.BuildAlphaMask(AssetManager.LoadImage(path));
            else
                btn.BuildAlphaMask(btn.ImageSource);
        }
    }

    private static void OnImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AlphaImageButton btn && string.IsNullOrWhiteSpace(btn.MaskSourcePath))
        {
            btn.BuildAlphaMask(e.NewValue as BitmapSource);
        }
    }

    private void BuildAlphaMask(BitmapSource? source)
    {
        _alphaMask = null;
        _maskWidth = 0;
        _maskHeight = 0;

        if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            return;

        try
        {
            const int maxDim = 256;
            double scale = Math.Min(1.0, maxDim / (double)Math.Max(source.PixelWidth, source.PixelHeight));
            BitmapSource target = scale < 1.0
                ? new TransformedBitmap(source, new ScaleTransform(scale, scale))
                : source;

            if (target.Format != PixelFormats.Bgra32 && target.Format != PixelFormats.Pbgra32)
                target = new FormatConvertedBitmap(target, PixelFormats.Bgra32, null, 0);

            int w = target.PixelWidth;
            int h = target.PixelHeight;
            int stride = w * 4;
            var pixels = new byte[stride * h];
            target.CopyPixels(pixels, stride, 0);

            var mask = new byte[w * h];
            for (int y = 0; y < h; y++)
            {
                int rowOffset = y * stride;
                int maskRow = y * w;
                for (int x = 0; x < w; x++)
                    mask[maskRow + x] = pixels[rowOffset + x * 4 + 3];
            }

            _alphaMask = mask;
            _maskWidth = w;
            _maskHeight = h;
            InvalidateVisual();
        }
        catch
        {
            _alphaMask = null;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        // Ensures HitTestCore is called across the full bounding box while children stay IsHitTestVisible=False.
        if (ActualWidth > 0 && ActualHeight > 0)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
#if DEBUG || DEVELOPER
            if (ShowDebugWireframe)
                DrawDebugOutline(dc);
#endif
        }
    }

#if DEBUG || DEVELOPER
    private void DrawDebugOutline(DrawingContext dc)
    {
        var rectPen = new Pen(new SolidColorBrush(Color.FromArgb(90, 255, 80, 80)), 1.0);
        dc.DrawRectangle(null, rectPen, new Rect(0.5, 0.5, Math.Max(0, ActualWidth - 1), Math.Max(0, ActualHeight - 1)));

        if (_alphaMask == null || _maskWidth < 2 || _maskHeight < 2) return;

        var pen = new Pen(new SolidColorBrush(Color.FromArgb(220, 255, 209, 102)), 1.5);
        pen.Freeze();
        double sx = ActualWidth / _maskWidth;
        double sy = ActualHeight / _maskHeight;
        byte th = AlphaThreshold;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            for (int y = 0; y < _maskHeight; y += 2)
            {
                int row = y * _maskWidth;
                for (int x = 0; x < _maskWidth; x += 2)
                {
                    bool solid = _alphaMask[row + x] >= th;
                    if (!solid) continue;

                    bool edge = x == 0 || y == 0 || x + 2 >= _maskWidth || y + 2 >= _maskHeight
                                || _alphaMask[row + x - 2] < th || _alphaMask[row + x + 2] < th
                                || _alphaMask[(y - 2) * _maskWidth + x] < th || _alphaMask[(y + 2) * _maskWidth + x] < th;
                    if (!edge) continue;

                    double px = x * sx;
                    double py = y * sy;
                    ctx.BeginFigure(new Point(px, py), false, false);
                    ctx.LineTo(new Point(px + sx * 1.6, py + sy * 1.6), true, false);
                }
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
#endif

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        var pt = hitTestParameters.HitPoint;
        if (pt.X < 0 || pt.Y < 0 || pt.X > ActualWidth || pt.Y > ActualHeight)
            return null;

        if (EnableAlphaHitTest && _alphaMask != null && _maskWidth > 0 && _maskHeight > 0 && ActualWidth > 0 && ActualHeight > 0)
        {
            int mx = Math.Clamp((int)(pt.X / ActualWidth * _maskWidth), 0, _maskWidth - 1);
            int my = Math.Clamp((int)(pt.Y / ActualHeight * _maskHeight), 0, _maskHeight - 1);
            if (_alphaMask[my * _maskWidth + mx] < AlphaThreshold)
                return null;
        }

        return new PointHitTestResult(this, pt);
    }

    private void AnimateHover(bool hovered)
    {
        if (!EnableHoverAnimation) return;
        var dur = TimeSpan.FromMilliseconds(160);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.022 : 1.0, dur) { EasingFunction = ease });
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.022 : 1.0, dur) { EasingFunction = ease });
        _glow.Color = HoverGlowColor;
        _glow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(hovered ? 0.65 : 0.0, dur) { EasingFunction = ease });
    }

    private void AnimatePress(bool pressed)
    {
        if (!EnableHoverAnimation) return;
        var dur = TimeSpan.FromMilliseconds(70);
        double target = pressed ? 0.985 : (IsMouseOver ? 1.022 : 1.0);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(target, dur));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(target, dur));
    }
}
