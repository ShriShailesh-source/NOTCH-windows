using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Island.App.Animation;

/// <summary>
/// A small light that travels round the island edge while an agent is working.
/// Drawn outside the shadowed shell so each frame only redraws this thin stroke.
/// Renders nothing and holds no frame callback while inactive.
/// </summary>
public sealed class EdgeComet : FrameworkElement
{
    private const double Thickness = 1.8;
    private const int TailSteps = 22;

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(EdgeComet),
        new FrameworkPropertyMetadata(new CornerRadius(16), FrameworkPropertyMetadataOptions.AffectsRender));

    private bool _active;
    private bool _running;
    private double _phase;
    private TimeSpan _lastFrame;
    private int _fadeVersion;
    private double _total;
    // Pens are kept between frames; only their dash offsets move, so nothing is re-laid out or redrawn by hand
    private readonly List<(Pen Pen, double Length)> _strips = new();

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
            CompositionTarget.Rendering += OnFrame;
        else
            CompositionTarget.Rendering -= OnFrame;
        InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame)
            return;

        double seconds = _lastFrame == TimeSpan.Zero ? 0 : Math.Min(0.1, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        // One lap takes 2.6s on the pill and up to 6s round a large panel
        double lap = Math.Clamp(Perimeter() / 210.0, 2.6, 6.0);
        _phase = (_phase + seconds / lap) % 1.0;
        MoveStrips();
    }

    private void MoveStrips()
    {
        double head = _phase * _total;
        foreach (var (pen, length) in _strips)
            pen.DashStyle.Offset = (length - head) / Thickness; // measured in pen widths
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
        _strips.Clear();
        _total = Perimeter();
        if (!_running || _total <= 0)
            return;

        var accent = TryFindResource("Brush.ActivityAgent") is SolidColorBrush brush
            ? brush.Color
            : Color.FromRgb(0x9D, 0x84, 0xF6);
        double tail = Math.Min(_total * 0.3, 170);

        // Many faint dashes that share a head: overlapping them gives a smooth fade along the tail
        for (int i = 0; i < TailSteps; i++)
            AddStrip(tail * (TailSteps - i) / TailSteps, Color.FromArgb(22, accent.R, accent.G, accent.B));

        AddStrip(8, Color.FromArgb(225, Lighten(accent.R), Lighten(accent.G), Lighten(accent.B)));
        MoveStrips();

        var shape = new Rect(Thickness / 2, Thickness / 2, ActualWidth - Thickness, ActualHeight - Thickness);
        double radius = Radius();
        foreach (var (pen, _) in _strips)
            dc.DrawRoundedRectangle(null, pen, shape, radius, radius);

        void AddStrip(double length, Color color)
        {
            var paint = new SolidColorBrush(color);
            paint.Freeze();
            var pen = new Pen(paint, Thickness)
            {
                DashCap = PenLineCap.Flat,
                DashStyle = new DashStyle(new[] { length / Thickness, (_total - length) / Thickness }, 0)
            };
            _strips.Add((pen, length));
        }

        static byte Lighten(byte channel) => (byte)(channel + (255 - channel) * 0.55);
    }
}
