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

    private bool _subscribed;
    private TimeSpan _startTime = TimeSpan.Zero;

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
            Bar1.Height = 5;
            Bar2.Height = 9;
            Bar3.Height = 6;
            Bar4.Height = 4;
        }
    }

    private void StartAnimation()
    {
        if (_subscribed) return;
        _startTime = TimeSpan.Zero;
        _subscribed = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void StopAnimation()
    {
        if (!_subscribed) return;
        _subscribed = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs args) return;
        if (_startTime == TimeSpan.Zero)
            _startTime = args.RenderingTime;

        double t = (args.RenderingTime - _startTime).TotalSeconds;
        Bar1.Height = 4.0 + 7.5 * (0.5 + 0.5 * Math.Sin(t * 7.2));
        Bar2.Height = 4.5 + 8.5 * (0.5 + 0.5 * Math.Sin(t * 8.6 + 1.3));
        Bar3.Height = 4.0 + 8.0 * (0.5 + 0.5 * Math.Sin(t * 6.5 + 2.6));
        Bar4.Height = 3.5 + 6.5 * (0.5 + 0.5 * Math.Sin(t * 9.1 + 4.1));
    }
}
