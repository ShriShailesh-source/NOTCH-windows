using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Island.App.Controls;

public partial class SparklineControl : UserControl
{
    public static readonly DependencyProperty StrokeBrushProperty =
        DependencyProperty.Register(nameof(StrokeBrush), typeof(Brush), typeof(SparklineControl),
            new PropertyMetadata(Brushes.Silver, (d, _) => ((SparklineControl)d).Redraw()));

    private IReadOnlyList<double> _values = Array.Empty<double>();
    private double _fixedMax = 100.0;
    private bool _autoScale;

    public Brush StrokeBrush
    {
        get => (Brush)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public SparklineControl()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Redraw();
    }

    public void SetSamples(IReadOnlyList<double> samples, bool autoScale = false, double fixedMax = 100.0)
    {
        _values = samples ?? Array.Empty<double>();
        _autoScale = autoScale;
        _fixedMax = fixedMax > 0 ? fixedMax : 100.0;
        Redraw();
    }

    private void Redraw()
    {
        double w = ActualWidth;
        double h = ActualHeight;
        if (w <= 4 || h <= 4 || _values.Count < 2)
        {
            LineStroke.Points.Clear();
            AreaFill.Points.Clear();
            return;
        }

        LineStroke.Stroke = StrokeBrush;
        AreaFill.Fill = StrokeBrush;

        double maxVal = _fixedMax;
        if (_autoScale)
        {
            maxVal = 1024.0;
            for (int i = 0; i < _values.Count; i++)
                if (_values[i] > maxVal) maxVal = _values[i];
        }

        var linePts = new PointCollection(_values.Count);
        var areaPts = new PointCollection(_values.Count + 2);

        double stepX = w / Math.Max(1, _values.Count - 1);
        areaPts.Add(new Point(0, h));

        for (int i = 0; i < _values.Count; i++)
        {
            double norm = Math.Clamp(_values[i] / maxVal, 0, 1);
            double x = i * stepX;
            double y = (h - 2) - norm * (h - 4);
            var pt = new Point(x, y);
            linePts.Add(pt);
            areaPts.Add(pt);
        }

        areaPts.Add(new Point(w, h));
        LineStroke.Points = linePts;
        AreaFill.Points = areaPts;
    }
}
