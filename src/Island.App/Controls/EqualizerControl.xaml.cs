using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Island.App.Controls;

public partial class EqualizerControl : UserControl
{
    public static readonly DependencyProperty IsPlayingProperty =
        DependencyProperty.Register(
            nameof(IsPlaying),
            typeof(bool),
            typeof(EqualizerControl),
            new PropertyMetadata(false, OnPlayStateChanged));

    // Runs on the screen's own frames so the motion is even. Bars are scaled, not resized,
    // so nothing is re-laid out and heights are not snapped to whole pixels.
    private bool _animating;
    private readonly Stopwatch _clock = new();

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public EqualizerControl()
    {
        InitializeComponent();
        Unloaded += (_, _) => StopAnimation();
    }

    private static void OnPlayStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EqualizerControl eq)
            eq.UpdateAnimationState();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        => UpdateAnimationState();

    private void UpdateAnimationState()
    {
        if (IsPlaying && IsVisible)
        {
            StartAnimation();
        }
        else
        {
            StopAnimation();
            SetHeights(5, 9, 6, 4);
        }
    }

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        _clock.Restart();
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopAnimation()
    {
        if (!_animating) return;
        _animating = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        double t = _clock.Elapsed.TotalSeconds;
        SetHeights(
            4.0 + 7.5 * (0.5 + 0.5 * Math.Sin(t * 7.2)),
            4.5 + 8.5 * (0.5 + 0.5 * Math.Sin(t * 8.6 + 1.3)),
            4.0 + 8.0 * (0.5 + 0.5 * Math.Sin(t * 6.5 + 2.6)),
            3.5 + 6.5 * (0.5 + 0.5 * Math.Sin(t * 9.1 + 4.1)));
    }

    private void SetHeights(double first, double second, double third, double fourth)
    {
        Scale1.ScaleY = first / Bar1.Height;
        Scale2.ScaleY = second / Bar2.Height;
        Scale3.ScaleY = third / Bar3.Height;
        Scale4.ScaleY = fourth / Bar4.Height;
    }
}
