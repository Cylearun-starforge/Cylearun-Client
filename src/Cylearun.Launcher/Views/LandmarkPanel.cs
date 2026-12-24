using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Cylearun.Core.Models;

namespace Cylearun.Launcher.Views;

/// <summary>Keep the terrain coordinates fixed. Move or omit only the label, giving the selected mark first choice.</summary>
public sealed class LandmarkPanel : Panel
{
    private const FrameworkPropertyMetadataOptions Layout =
        FrameworkPropertyMetadataOptions.AffectsArrange | FrameworkPropertyMetadataOptions.AffectsRender;

    public static readonly DependencyProperty MapProperty = DependencyProperty.Register(
        nameof(Map), typeof(GameMapInfo), typeof(LandmarkPanel), new FrameworkPropertyMetadata(null, Layout));
    public static readonly DependencyProperty HighlightProperty = DependencyProperty.Register(
        nameof(Highlight), typeof(MapLandmark), typeof(LandmarkPanel), new FrameworkPropertyMetadata(null, Layout));

    public GameMapInfo? Map { get => (GameMapInfo?)GetValue(MapProperty); set => SetValue(MapProperty, value); }
    public MapLandmark? Highlight { get => (MapLandmark?)GetValue(HighlightProperty); set => SetValue(HighlightProperty, value); }

    private List<(Point Pin, Rect Text, bool Active)> _markers = new();

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement item in InternalChildren) item.Measure(availableSize);
        return new Size();
    }

    protected override Size ArrangeOverride(Size size)
    {
        var next = new List<(Point Pin, Rect Text, bool Active)>();
        ArrangeLabels(size, next);
        // The item containers can arrive after the map was painted, without changing its size.
        if (!_markers.SequenceEqual(next))
        {
            _markers = next;
            InvalidateVisual();
        }
        return size;
    }

    private void ArrangeLabels(Size size, List<(Point Pin, Rect Text, bool Active)> next)
    {
        foreach (UIElement item in InternalChildren) item.Opacity = 0;
        if (Map?.Preview is not { } image || size.Width == 0 || size.Height == 0) return;

        // This overlay spans the viewport. The image uses Stretch=Uniform and may be letterboxed.
        double scale = Math.Min(size.Width / image.Width, size.Height / image.Height);
        Point Project(double x, double y) => new(size.Width / 2 + (x - .5) * image.Width * scale,
            size.Height / 2 + (y - .5) * image.Height * scale);
        var occupied = Map.SpawnPoints.Select(s => Around(Project(s.NormX, s.NormY), 26)).ToList();
        occupied.AddRange(Map.Landmarks.Select(m => Around(Project(m.X, m.Y), 6)));

        foreach (var child in InternalChildren.Cast<FrameworkElement>()
                     .OrderByDescending(c => ReferenceEquals(c.DataContext, Highlight)))
        {
            if (child.DataContext is not MapLandmark mark) continue;
            var anchor = Project(mark.X, mark.Y);
            bool active = mark == Highlight;
            var slot = PlaceLabel(anchor, child.DesiredSize, size, occupied);
            if (active && slot.IsEmpty)
                slot = FindNearestSpace(anchor, child.DesiredSize, size, occupied);
            next.Add((anchor, slot, active));
            if (slot.IsEmpty) continue;
            child.Arrange(slot);
            child.Opacity = Highlight == null || active ? 1 : .65;
            occupied.Add(Rect.Inflate(slot, 4, 4));
        }
    }

    private static Rect Around(Point p, double r) => new(p.X - r, p.Y - r, 2 * r, 2 * r);

    private static Rect PlaceLabel(Point pin, Size label, Size viewport, List<Rect> occupied)
    {
        if (label.Width > viewport.Width || label.Height > viewport.Height) return Rect.Empty;
        double left = Math.Clamp(pin.X - label.Width / 2, 0, viewport.Width - label.Width);
        double top = Math.Clamp(pin.Y - label.Height / 2, 0, viewport.Height - label.Height);
        foreach (var gap in new[] { 12, 34, 58 })
        {
            foreach (var point in new[]
            {
                new Point(left, pin.Y - label.Height - gap), new Point(left, pin.Y + gap),
                new Point(pin.X + gap, top), new Point(pin.X - gap - label.Width, top)
            })
            {
                var candidate = new Rect(point, label);
                if (new Rect(viewport).Contains(candidate) && !occupied.Any(candidate.IntersectsWith))
                    return candidate;
            }
        }
        return Rect.Empty;
    }

    // Only the explicitly selected mark can use a longer leader. Leave the remaining labels
    // in the list when there isn't room next to their pins.
    private static Rect FindNearestSpace(Point pin, Size label, Size viewport, List<Rect> occupied)
    {
        var best = Rect.Empty;
        var distance = double.PositiveInfinity;
        for (double y = 0; y + label.Height <= viewport.Height; y += 8)
        for (double x = 0; x + label.Width <= viewport.Width; x += 16)
        {
            var candidate = new Rect(x, y, label.Width, label.Height);
            double cost = (NearestEdge(pin, candidate) - pin).LengthSquared;
            if (cost >= distance || occupied.Any(candidate.IntersectsWith)) continue;
            distance = cost;
            best = candidate;
        }
        return best;
    }

    private static Point NearestEdge(Point pin, Rect box) =>
        new(Math.Clamp(pin.X, box.Left, box.Right), Math.Clamp(pin.Y, box.Top, box.Bottom));

    protected override void OnRender(DrawingContext dc)
    {
        var line = new Pen(Brushes.Gold, 1.4);
        var accent = new Pen(Brushes.White, 2);
        var outline = new Pen(Brushes.Black, 1.5);
        foreach (var (pin, box, active) in _markers.AsEnumerable().Reverse())
        {
            if (!box.IsEmpty)
                dc.DrawLine(active ? accent : line, pin, NearestEdge(pin, box));
            dc.DrawEllipse(Brushes.Gold, outline, pin, 4.5, 4.5);
            if (active)
            {
                dc.DrawEllipse(null, accent, pin, 10, 10);
                dc.DrawEllipse(null, line, pin, 26, 26);
            }
        }
    }
}
