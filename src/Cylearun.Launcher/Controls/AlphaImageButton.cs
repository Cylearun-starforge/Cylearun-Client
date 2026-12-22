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
/// Irregular-shape button that performs pixel-alpha hit-testing against a compact
/// downsampled alpha grid (up to 256x256), preventing transparent regions of
/// honeycomb buttons from blocking adjacent controls.
/// </summary>
public class AlphaImageButton : Button
{
    public static readonly DependencyProperty ImageSourcePathProperty =
        DependencyProperty.Register(nameof(ImageSourcePath), typeof(string), typeof(AlphaImageButton),
            new PropertyMetadata(string.Empty, OnImageSourcePathChanged));

    public static readonly DependencyProperty ImageSourceProperty =
        DependencyProperty.Register(nameof(ImageSource), typeof(BitmapSource), typeof(AlphaImageButton),
            new PropertyMetadata(null, OnImageSourceChanged));

    public static readonly DependencyProperty AlphaThresholdProperty =
        DependencyProperty.Register(nameof(AlphaThreshold), typeof(byte), typeof(AlphaImageButton),
            new PropertyMetadata((byte)20));

    public static readonly DependencyProperty ImageStretchProperty =
        DependencyProperty.Register(nameof(ImageStretch), typeof(Stretch), typeof(AlphaImageButton),
            new PropertyMetadata(Stretch.Fill));

    public static readonly DependencyProperty EnableAlphaHitTestProperty =
        DependencyProperty.Register(nameof(EnableAlphaHitTest), typeof(bool), typeof(AlphaImageButton),
            new PropertyMetadata(true));

    public static readonly DependencyProperty HoverGlowColorProperty =
        DependencyProperty.Register(nameof(HoverGlowColor), typeof(Color), typeof(AlphaImageButton),
            new PropertyMetadata(Color.FromRgb(0x39, 0xBE, 0xF1)));

    public string ImageSourcePath
    {
        get => (string)GetValue(ImageSourcePathProperty);
        set => SetValue(ImageSourcePathProperty, value);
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
    }

    private static void OnImageSourcePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AlphaImageButton btn && e.NewValue is string path)
        {
            btn.ImageSource = AssetManager.LoadImage(path);
        }
    }

    private static void OnImageSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AlphaImageButton btn)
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
            int maxDim = 256;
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
                {
                    mask[maskRow + x] = pixels[rowOffset + x * 4 + 3];
                }
            }

            _alphaMask = mask;
            _maskWidth = w;
            _maskHeight = h;
        }
        catch
        {
            _alphaMask = null;
        }
    }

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
        var dur = TimeSpan.FromMilliseconds(160);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(hovered ? 1.022 : 1.0, dur) { EasingFunction = ease });
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(hovered ? 1.022 : 1.0, dur) { EasingFunction = ease });
        _glow.Color = HoverGlowColor;
        _glow.BeginAnimation(DropShadowEffect.OpacityProperty, new DoubleAnimation(hovered ? 0.65 : 0.0, dur) { EasingFunction = ease });
    }

    private void AnimatePress(bool pressed)
    {
        var dur = TimeSpan.FromMilliseconds(70);
        double target = pressed ? 0.985 : (IsMouseOver ? 1.022 : 1.0);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(target, dur));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(target, dur));
    }
}
