using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Island.App.Animation;

/// <summary>
/// A soft light that glides round the island edge while an agent is working: a glowing head and a
/// tail that thins and fades away. Drawn outside the shadowed shell so each frame only redraws this.
/// Renders nothing and holds no frame callback while inactive.
/// </summary>
public sealed class EdgeComet : FrameworkElement
{
    private const double Thickness = 1.8;
    private const double GlowSize = 11;
    private const int TailSteps = 20;

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(EdgeComet),
        new FrameworkPropertyMetadata(new CornerRadius(16), FrameworkPropertyMetadataOptions.AffectsRender));

    private bool _active;
    private bool _running;
    private double _phase;
    private TimeSpan _lastFrame;
    private int _fadeVersion;
    private double _total;
    private double _radius;
    // Redrawn in place every frame, so moving the light never causes a layout pass
    private readonly DrawingGroup _light = new();
    private readonly (Pen Pen, double Reach)[] _tail = new (Pen, double)[TailSteps];
    private Brush? _glow;
    private Brush? _core;

    public EdgeComet()
    {
        IsHitTestVisible = false;
        Opacity = 0;
        // Pixel snapping would make the light move in steps
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        IsVisibleChanged += (_, _) => UpdateRunning();
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value)
                return;
            _active = value;
            int version = ++_fadeVersion;
            var fade = new DoubleAnimation(value ? 1.0 : 0.0, TimeSpan.FromMilliseconds(300));
            if (!value)
            {
                fade.Completed += (_, _) =>
                {
                    if (version == _fadeVersion)
                        UpdateRunning();
                };
            }
            BeginAnimation(OpacityProperty, fade);
            if (value)
                UpdateRunning();
        }
    }

    private void UpdateRunning()
    {
        bool run = IsVisible && (_active || Opacity > 0.001);
        if (run == _running)
            return;
        _running = run;
        _lastFrame = TimeSpan.Zero;
        if (run)
            AmbientFrames.Add(OnFrame);
        else
            AmbientFrames.Remove(OnFrame);
        InvalidateVisual();
    }

    private void OnFrame(TimeSpan now)
    {
        if (now == _lastFrame)
            return;

        double seconds = _lastFrame == TimeSpan.Zero ? 0 : Math.Min(0.1, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        // One lap takes 3.2s on the pill and up to 6.5s round a large panel
        double lap = Math.Clamp(_total / 190.0, 3.2, 6.5);
        _phase = (_phase + seconds / lap) % 1.0;
        DrawLight();
    }

    private void DrawLight()
    {
        using var dc = _light.Open();
        if (!_running || _total <= 0 || _glow is null)
            return;

        double head = _phase * _total;
        double length = Math.Min(_total * 0.34, 190);
        var tip = PointAt(head);
        dc.DrawEllipse(_glow, null, tip, GlowSize, GlowSize);

        // Lines that share a head: each shorter one is a little wider and brighter, which gives the taper
        foreach (var (pen, reach) in _tail)
            dc.DrawGeometry(null, pen, Stretch(head - length * reach, head));
        dc.DrawEllipse(_core, null, tip, 3.2, 3.2);
    }

    // The part of the outline between two distances, following the corners
    private StreamGeometry Stretch(double from, double to)
    {
        var line = new StreamGeometry();
        using (var path = line.Open())
        {
            path.BeginFigure(PointAt(from), false, false);
            // Small steps round the corners, one jump along each straight side
            for (double at = from + StepAt(from); at < to; at += StepAt(at))
                path.LineTo(PointAt(at), true, true);
            path.LineTo(PointAt(to), true, true);
        }
        line.Freeze();
        return line;
    }

    private double StepAt(double distance)
    {
        double d = distance % _total;
        if (d < 0)
            d += _total;

        double across = ActualWidth - Thickness - 2 * _radius, down = ActualHeight - Thickness - 2 * _radius;
        double corner = Math.PI * _radius / 2;
        ReadOnlySpan<double> parts = [across / 2, corner, down, corner, across, corner, down, corner, across / 2];
        for (int i = 0; i < parts.Length; i++)
        {
            if (d < parts[i])
            {
                double left = parts[i] - d + 0.01;
                return i % 2 == 0 ? left : Math.Min(left, 2.5);
            }
            d -= parts[i];
        }
        return 2.5;
    }

    // Walks the outline clockwise from the top centre
    private Point PointAt(double distance)
    {
        double d = distance % _total;
        if (d < 0)
            d += _total;

        const double o = Thickness / 2;
        double w = ActualWidth - Thickness, h = ActualHeight - Thickness, r = _radius;
        double across = w - 2 * r, down = h - 2 * r, corner = Math.PI * r / 2;

        if (d < across / 2) return new Point(o + w / 2 + d, o);
        d -= across / 2;
        if (d < corner) return Corner(o + w - r, o + r, -90, d);
        d -= corner;
        if (d < down) return new Point(o + w, o + r + d);
        d -= down;
        if (d < corner) return Corner(o + w - r, o + h - r, 0, d);
        d -= corner;
        if (d < across) return new Point(o + w - r - d, o + h);
        d -= across;
        if (d < corner) return Corner(o + r, o + h - r, 90, d);
        d -= corner;
        if (d < down) return new Point(o, o + h - r - d);
        d -= down;
        if (d < corner) return Corner(o + r, o + r, 180, d);
        d -= corner;
        return new Point(o + r + d, o);

        Point Corner(double x, double y, double startDegrees, double along)
        {
            double angle = startDegrees * Math.PI / 180 + (r > 0 ? along / r : 0);
            return new Point(x + r * Math.Cos(angle), y + r * Math.Sin(angle));
        }
    }

    private double Radius()
        => Math.Max(0, Math.Min(CornerRadius.TopLeft - Thickness / 2,
            Math.Min(ActualWidth - Thickness, ActualHeight - Thickness) / 2));

    private double Perimeter()
    {
        double w = ActualWidth - Thickness, h = ActualHeight - Thickness, r = Radius();
        return w <= 0 || h <= 0 ? 0 : 2 * (w - 2 * r) + 2 * (h - 2 * r) + 2 * Math.PI * r;
    }

    // Runs only when the size, corner or running state changes
    protected override void OnRender(DrawingContext dc)
    {
        _total = Perimeter();
        _radius = Radius();
        if (_running && _total > 0)
        {
            var accent = TryFindResource("Brush.ActivityAgent") is SolidColorBrush brush
                ? brush.Color
                : Color.FromRgb(0x9D, 0x84, 0xF6);
            for (int i = 0; i < TailSteps; i++)
            {
                // 1 for the longest, faintest line and near 0 for the short bright one at the head
                double reach = Math.Pow((TailSteps - i) / (double)TailSteps, 1.6);
                double heat = 1 - reach;
                var paint = new SolidColorBrush(Lighten(accent, heat * heat * 0.75, 25));
                var pen = new Pen(paint, 0.9 + heat * (Thickness - 0.7))
                {
                    StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
                };
                pen.Freeze();
                _tail[i] = (pen, reach);
            }
            _glow = Fade(Lighten(accent, 0.25, 110), Lighten(accent, 0.1, 36));
            _core = Fade(Lighten(accent, 0.95, 255), Lighten(accent, 0.7, 150));
        }
        DrawLight();
        dc.DrawDrawing(_light);
    }

    private static Color Lighten(Color c, double amount, byte alpha)
    {
        byte Up(byte channel) => (byte)(channel + (255 - channel) * amount);
        return Color.FromArgb(alpha, Up(c.R), Up(c.G), Up(c.B));
    }

    private static Brush Fade(Color centre, Color middle)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(centre, 0));
        brush.GradientStops.Add(new GradientStop(middle, 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, middle.R, middle.G, middle.B), 1));
        brush.Freeze();
        return brush;
    }
}
