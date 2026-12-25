using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Island.App.Animation;

/// <summary>
/// Turns the island outline into a progress bar, filling clockwise from the top centre.
/// The caller supplies how far along things are; it is read on every frame so the fill glides.
/// Renders nothing and holds no frame callback while there is nothing to show.
/// </summary>
public sealed class EdgeProgress : FrameworkElement
{
    private const double Thickness = 2.0;

    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(EdgeProgress),
        new FrameworkPropertyMetadata(new CornerRadius(16), FrameworkPropertyMetadataOptions.AffectsRender));

    private readonly SolidColorBrush _paint = new(Colors.White);
    private readonly SolidColorBrush _track = new(Colors.Transparent);
    private Func<double>? _source;
    private double _total;
    private double _shown;
    private bool _running;
    private TimeSpan _lastFrame;
    private int _fadeVersion;

    public EdgeProgress()
    {
        IsHitTestVisible = false;
        Opacity = 0;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        IsVisibleChanged += (_, _) => UpdateRunning();
    }

    public bool IsShowing => _source is not null;

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    /// <summary>Shows progress from 0 to 1, or fades the edge out when <paramref name="source"/> is null.</summary>
    public void Show(Func<double>? source, Color color)
    {
        if (source is not null)
        {
            _paint.Color = color;
            _track.Color = Color.FromArgb(45, color.R, color.G, color.B);
        }

        bool changed = (source is null) != (_source is null);
        _source = source;
        if (!changed)
            return;

        int version = ++_fadeVersion;
        var fade = new DoubleAnimation(source is null ? 0.0 : 1.0, TimeSpan.FromMilliseconds(300));
        if (source is null)
        {
            fade.Completed += (_, _) =>
            {
                if (version == _fadeVersion)
                    UpdateRunning();
            };
        }
        BeginAnimation(OpacityProperty, fade);
        UpdateRunning();
    }

    private void UpdateRunning()
    {
        bool run = IsVisible && (_source is not null || Opacity > 0.001);
        if (run == _running)
            return;
        _running = run;
        _lastFrame = TimeSpan.Zero;
        if (run)
        {
            CompositionTarget.Rendering += OnFrame;
        }
        else
        {
            CompositionTarget.Rendering -= OnFrame;
            _shown = 0;
        }
        InvalidateVisual();
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame)
            return;
        double seconds = _lastFrame == TimeSpan.Zero ? 0 : Math.Min(0.1, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;

        if (_source is null)
            return; // fading out: leave the fill where it was

        double target = Math.Clamp(_source(), 0.0, 1.0);
        double next = _shown + (target - _shown) * Math.Min(1.0, seconds * 9.0);
        // Skip changes too small to see, so a long timer costs very little
        if (Math.Abs(next - _shown) * _total < 0.1)
            return;
        _shown = next;
        InvalidateVisual(); // redraw: editing the pen's dashes in place did not reach the screen
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - Thickness, h = ActualHeight - Thickness;
        if (!_running || w <= 0 || h <= 0)
            return;

        double r = Math.Max(0, Math.Min(CornerRadius.TopLeft - Thickness / 2, Math.Min(w, h) / 2));
        _total = 2 * (w - 2 * r) + 2 * (h - 2 * r) + 2 * Math.PI * r;

        const double o = Thickness / 2;
        var size = new Size(r, r);
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            path.BeginFigure(new Point(o + w / 2, o), false, false);
            path.LineTo(new Point(o + w - r, o), true, true);
            path.ArcTo(new Point(o + w, o + r), size, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(o + w, o + h - r), true, true);
            path.ArcTo(new Point(o + w - r, o + h), size, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(o + r, o + h), true, true);
            path.ArcTo(new Point(o, o + h - r), size, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(o, o + r), true, true);
            path.ArcTo(new Point(o + r, o), size, 0, false, SweepDirection.Clockwise, true, true);
            path.LineTo(new Point(o + w / 2, o), true, true);
        }
        outline.Freeze();

        dc.DrawGeometry(null, new Pen(_track, Thickness), outline);

        // Dash lengths are measured in pen widths: one dash as long as the progress, then a gap longer than the outline
        double length = _shown * _total / Thickness;
        if (length <= 0)
            return;
        var dashes = new DashStyle(new[] { length, _total / Thickness + 2 }, 0);
        dc.DrawGeometry(null, new Pen(_paint, Thickness) { DashCap = PenLineCap.Flat, DashStyle = dashes }, outline);
    }
}
