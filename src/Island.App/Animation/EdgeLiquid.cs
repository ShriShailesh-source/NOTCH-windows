using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Island.App.Animation;

/// <summary>
/// A pool of light along the bottom of the island that sloshes from side to side while it is in use.
/// The shapes are drawn once; each frame only moves the gradients, so it stays smooth and cheap.
/// Renders nothing and holds no frame callback while inactive.
/// </summary>
public sealed class EdgeLiquid : FrameworkElement
{
    private const double Thickness = 2.2;
    private const double FlowSeconds = 4; // then it comes to rest, so an open panel costs nothing
    private const double SlowDownSeconds = 1.5;

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(EdgeLiquid),
        new FrameworkPropertyMetadata(new CornerRadius(16), FrameworkPropertyMetadataOptions.AffectsRender));

    // The main pool, a slower deeper one behind it, and the faint glow they throw up into the island
    private readonly RadialGradientBrush _pool = Light((0x7F, 0xF0, 0xFF, 255, 0), (0x3C, 0x8C, 0xFF, 190, 0.55), (0x3C, 0x8C, 0xFF, 0, 1));
    private readonly RadialGradientBrush _deep = Light((0x8D, 0x6B, 0xFF, 220, 0), (0x8D, 0x6B, 0xFF, 120, 0.5), (0x8D, 0x6B, 0xFF, 0, 1));
    private readonly RadialGradientBrush _glow = Light((0x5A, 0xC8, 0xFF, 80, 0), (0x3C, 0x8C, 0xFF, 28, 0.55), (0x3C, 0x8C, 0xFF, 0, 1));

    private bool _active;
    private bool _running;
    private bool _flowing;
    private double _flowLeft;
    private double _time;
    private TimeSpan _lastFrame;
    private int _fadeVersion;

    public EdgeLiquid()
    {
        IsHitTestVisible = false;
        Opacity = 0;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        IsVisibleChanged += (_, _) => UpdateRunning();
    }

    /// <summary>The colours of the light; none puts its own back.</summary>
    public void Paint((Color Near, Color Far)? light)
    {
        static void Set(RadialGradientBrush brush, Color first, Color rest)
        {
            for (int i = 0; i < brush.GradientStops.Count; i++)
            {
                var to = i == 0 ? first : rest;
                brush.GradientStops[i].Color = Color.FromArgb(brush.GradientStops[i].Color.A, to.R, to.G, to.B);
            }
        }
        if (light is { } l)
        {
            Set(_pool, l.Near, l.Near);
            Set(_deep, l.Far, l.Far);
            Set(_glow, l.Near, l.Near);
            return;
        }
        var blue = Color.FromRgb(0x3C, 0x8C, 0xFF);
        var violet = Color.FromRgb(0x8D, 0x6B, 0xFF);
        Set(_pool, Color.FromRgb(0x7F, 0xF0, 0xFF), blue);
        Set(_deep, violet, violet);
        Set(_glow, Color.FromRgb(0x5A, 0xC8, 0xFF), blue);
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
            var fade = new DoubleAnimation(value ? 1.0 : 0.0, TimeSpan.FromMilliseconds(400))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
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
            {
                UpdateRunning();
                Stir();
            }
        }
    }

    internal bool IsFlowing => _flowing;

    /// <summary>Sets the light moving again for a few seconds.</summary>
    public void Stir()
    {
        _flowLeft = FlowSeconds;
        SetFlowing(_running);
    }

    private void SetFlowing(bool flow)
    {
        if (flow == _flowing)
            return;
        _flowing = flow;
        _lastFrame = TimeSpan.Zero;
        if (flow)
            AmbientFrames.Add(OnFrame);
        else
            AmbientFrames.Remove(OnFrame);
    }

    private static RadialGradientBrush Light(params (int R, int G, int B, int A, double At)[] stops)
    {
        var brush = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute };
        foreach (var s in stops)
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)s.A, (byte)s.R, (byte)s.G, (byte)s.B), s.At));
        return brush;
    }

    private void UpdateRunning()
    {
        bool run = IsVisible && (_active || Opacity > 0.001);
        if (run == _running)
            return;
        _running = run;
        SetFlowing(run && _flowLeft > 0);
        InvalidateVisual();
    }

    private void OnFrame(TimeSpan now)
    {
        if (now == _lastFrame)
            return;
        double seconds = _lastFrame == TimeSpan.Zero ? 0 : Math.Min(0.05, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;
        _time += seconds * Math.Min(1, _flowLeft / SlowDownSeconds);
        _flowLeft -= seconds;
        Flow();
        if (_flowLeft <= 0)
            SetFlowing(false);
    }

    private void Flow()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        // Sine motion slows into each side and speeds up through the middle, the way water does
        double main = Math.Sin(_time * Math.Tau / 4.2);
        double slow = Math.Sin(_time * Math.Tau / 6.1 + 2.2);
        double swell = 1.0 + 0.14 * Math.Sin(_time * Math.Tau / 2.3);
        double depth = Math.Min(h * 0.75, 62);

        Place(_pool, w * (0.5 + 0.34 * main), h, Math.Min(w * 0.36, 180) * swell, depth);
        Place(_deep, w * (0.5 - 0.36 * slow), h, Math.Min(w * 0.3, 150), depth * 0.85);
        Place(_glow, w * (0.5 + 0.28 * main), h + 3, Math.Min(w * 0.34, 170), Math.Min(h * 0.55, 40) * swell);
    }

    private static void Place(RadialGradientBrush brush, double x, double y, double radiusX, double radiusY)
    {
        var centre = new Point(x, y);
        brush.Center = centre;
        brush.GradientOrigin = centre;
        brush.RadiusX = radiusX;
        brush.RadiusY = radiusY;
    }

    // Runs only when the size, corner or running state changes
    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - Thickness, h = ActualHeight - Thickness;
        if (!_running || w <= 0 || h <= 0)
            return;

        double r = Math.Max(0, Math.Min(CornerRadius.TopLeft - Thickness / 2, Math.Min(w, h) / 2));
        var shape = new Rect(Thickness / 2, Thickness / 2, w, h);
        Flow();
        dc.DrawRoundedRectangle(_glow, null, shape, r, r);
        dc.DrawRoundedRectangle(null, new Pen(_deep, Thickness), shape, r, r);
        dc.DrawRoundedRectangle(null, new Pen(_pool, Thickness), shape, r, r);
    }
}
