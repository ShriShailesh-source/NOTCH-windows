using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Island.App.Animation;

/// <summary>
/// The clock for the animations that never stop (sound bars, comet, lights, sound lines).
/// It runs in step with the screen but skips frames evenly on fast ones, so movement stays smooth
/// without redrawing the whole see-through window 165 times a second. Slower again on battery.
/// </summary>
public static class AmbientFrames
{
    /// <summary>For repeating WPF animations, which are small enough to look right at this pace.</summary>
    public const int PerSecond = 30;

    private static double TargetPerSecond => SystemParameters.PowerLineStatus == PowerLineStatus.Offline ? 35 : 70; // clear of the halfway points for 60, 120, 144 and 165 Hz

    private static readonly List<Action<TimeSpan>> Listeners = new();
    private static TimeSpan _lastScreenTime;
    private static double _screenFrameMs = 1000.0 / 60;
    private static double _target = 70;
    private static TimeSpan _lastDrawn;
    private static int _untilPowerCheck;

    /// <summary>Holds a repeating WPF animation to a gentle pace.</summary>
    public static void Limit(Timeline animation) => Timeline.SetDesiredFrameRate(animation, PerSecond);

    public static void Add(Action<TimeSpan> listener)
    {
        Listeners.Add(listener);
        if (Listeners.Count == 1)
            CompositionTarget.Rendering += OnScreenFrame;
    }

    public static void Remove(Action<TimeSpan> listener)
    {
        if (Listeners.Remove(listener) && Listeners.Count == 0)
            CompositionTarget.Rendering -= OnScreenFrame;
    }

    /// <summary>How many screen frames each drawn frame lasts: always a whole number, so steps stay even.</summary>
    public static int FramesPerDraw(double screenFrameMs, double targetPerSecond)
        => Math.Max(1, (int)Math.Round(1000.0 / screenFrameMs / targetPerSecond));

    private static void OnScreenFrame(object? sender, EventArgs e)
    {
        // WPF can raise this twice for one frame
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastScreenTime)
            return;

        // Learn the screen's own pace from its shortest gaps; longer ones are missed frames
        double gap = (now - _lastScreenTime).TotalMilliseconds;
        _lastScreenTime = now;
        if (gap is > 2 and < 40)
            _screenFrameMs += (gap - _screenFrameMs) * (gap < _screenFrameMs ? 0.3 : 0.002);

        if (--_untilPowerCheck <= 0)
        {
            _untilPowerCheck = 300;
            _target = TargetPerSecond;
        }
        // Judged by time, not by counting, so a missed frame does not push the next one late
        double wait = (FramesPerDraw(_screenFrameMs, _target) - 0.5) * _screenFrameMs;
        if ((now - _lastDrawn).TotalMilliseconds < wait)
            return;
        _lastDrawn = now;

        // A listener may remove itself while being called
        foreach (var listener in Listeners.ToArray())
            listener(now);
    }
}
