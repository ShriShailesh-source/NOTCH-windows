using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Island.App.Animation;

/// <summary>
/// Backdrop of the music screen: a glow round the inside edge and flowing sound lines, both in the
/// song's colour. The lines are drawn once and only slid sideways, and they stand still while paused.
/// </summary>
public sealed class MediaBackdrop : FrameworkElement
{
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius), typeof(CornerRadius), typeof(MediaBackdrop),
        new FrameworkPropertyMetadata(new CornerRadius(36), OnShapeChanged));

    // Each line: waves across the panel, height, thickness, seconds to travel one panel width (negative goes the other way)
    private static readonly (int Cycles, double Height, double Phase, double Width, double Seconds)[] Lines =
    {
        (3, 15, 0.0, 1.6, 10),
        (4, 11, 2.0, 1.3, 10),
        (2, 19, 3.1, 1.3, -15)
    };

    private readonly DrawingVisual[] _waves = { new(), new(), new() };
    private readonly TranslateTransform[] _shifts = { new(), new(), new() };
    // Holds the lines so one still mask can fade them where the buttons sit
    private readonly ContainerVisual _lines = new();
    private Color _colour = Colors.Transparent;
    private bool _playing;
    private ImageSource? _glow;
    private bool _running;
    private double _time;
    private TimeSpan _lastFrame;

    public MediaBackdrop()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;
        for (int i = 0; i < _waves.Length; i++)
        {
            _waves[i].Transform = _shifts[i];
            _lines.Children.Add(_waves[i]);
        }
        AddVisualChild(_lines);
        IsVisibleChanged += (_, _) => UpdateRunning();
        SizeChanged += (_, _) => Redraw();
    }

    public CornerRadius CornerRadius
    {
        get => (CornerRadius)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public bool Playing
    {
        get => _playing;
        set
        {
            _playing = value;
            UpdateRunning();
        }
    }

    public Color Colour
    {
        get => _colour;
        set
        {
            if (_colour == value)
                return;
            _colour = value;
            Redraw();
        }
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _lines;

    private static void OnShapeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var backdrop = (MediaBackdrop)d;
        backdrop.UpdateClip();
    }

    private void Redraw()
    {
        UpdateClip();
        FadeBehindButtons();
        DrawWaves();
        BakeGlow();
        InvalidateVisual();
    }

    private double Radius() => Math.Max(0, Math.Min(CornerRadius.TopLeft, Math.Min(ActualWidth, ActualHeight) / 2));

    private void UpdateClip()
    {
        double r = Radius();
        Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), r, r);
    }

    private void FadeBehindButtons()
    {
        var mask = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(0, 0),
            EndPoint = new Point(Math.Max(1, ActualWidth), 0)
        };
        foreach (var (at, alpha) in new (double, byte)[] { (0, 255), (0.21, 255), (0.31, 28), (0.69, 28), (0.79, 255), (1, 255) })
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 0, 0, 0), at));
        mask.Freeze();
        _lines.OpacityMask = mask;
    }

    // A soft rim glow with no line: many very faint strokes of growing width, outer half clipped away.
    // It is painted once into a half-size picture, because painting the strokes on every frame made the island stutter.
    private void BakeGlow()
    {
        _glow = null;
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2 || _colour.A == 0)
            return;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(0.5, 0.5));
            double r = Math.Min(36, h / 2);
            for (int i = 1; i <= 14; i++)
                dc.DrawRoundedRectangle(null, new Pen(Paint(5), i * 2.8), new Rect(0, 0, w, h), r, r);
        }

        var bitmap = new RenderTargetBitmap((int)(w / 2), (int)(h / 2), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        _glow = bitmap;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_glow is not null)
            dc.DrawImage(_glow, new Rect(0, 0, ActualWidth, ActualHeight));
    }

    private SolidColorBrush Paint(byte alpha, Color? colour = null)
    {
        var c = colour ?? _colour;
        var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        brush.Freeze();
        return brush;
    }

    private void DrawWaves()
    {
        double w = ActualWidth, middle = ActualHeight * 0.74;
        // The song colour, a lighter one and a cooler one, so the three lines stay apart
        var light = Color.FromRgb((byte)((_colour.R + 255) / 2), (byte)((_colour.G + 255) / 2), (byte)((_colour.B + 255) / 2));
        var cool = Color.FromRgb((byte)((_colour.B + _colour.R) / 2), (byte)(_colour.R / 2 + 40), (byte)Math.Min(255, _colour.G / 2 + 150));
        var colours = new[] { _colour, light, cool };
        var strengths = new byte[] { 190, 120, 130 };

        for (int n = 0; n < Lines.Length; n++)
        {
            using var dc = _waves[n].RenderOpen();
            if (w <= 0 || ActualHeight <= 0 || _colour.A == 0)
                continue;

            var line = Lines[n];
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                // Two panel widths long, so sliding by one width loops without a seam
                for (double x = 0; x <= w * 2 + 4; x += 4)
                {
                    var point = new Point(x, middle + line.Height * Math.Sin(Math.Tau * line.Cycles * x / w + line.Phase));
                    if (x == 0) g.BeginFigure(point, false, false);
                    else g.LineTo(point, true, true);
                }
            }
            path.Freeze();
            dc.DrawGeometry(null, new Pen(Paint(strengths[n], colours[n]), line.Width), path);
        }
        Slide();
    }

    private void Slide()
    {
        double w = ActualWidth;
        for (int n = 0; n < Lines.Length; n++)
        {
            double travelled = _time / Math.Abs(Lines[n].Seconds) % 1.0;
            _shifts[n].X = Lines[n].Seconds > 0 ? -travelled * w : -(1.0 - travelled) * w;
        }
    }

    private void UpdateRunning()
    {
        bool run = _playing && IsVisible;
        if (run == _running)
            return;
        _running = run;
        _lastFrame = TimeSpan.Zero;
        if (run)
            CompositionTarget.Rendering += OnFrame;
        else
            CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame)
            return;
        if (_lastFrame != TimeSpan.Zero)
            _time += Math.Min(0.05, (now - _lastFrame).TotalSeconds);
        _lastFrame = now;
        Slide();
    }
}
