using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Island.App.Animation;

/// <summary>
/// The clock for the animations that never stop (sound bars, comet, lights, sound lines).
/// Plugged in, it follows the screen. On battery it ticks about 30 times a second, so the
/// island asks much less of the laptop while music plays or an agent works.
/// </summary>
public static class AmbientFrames
{
    private static readonly List<Action<TimeSpan>> Listeners = new();
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static DispatcherTimer? _timer;
    private static bool _watching;
    private static bool _screenRate;
    private static TimeSpan _lastScreenTime;

    public static bool OnBattery => SystemParameters.PowerLineStatus == PowerLineStatus.Offline;

    public static void Add(Action<TimeSpan> listener)
    {
        if (!_watching)
        {
            _watching = true;
            var dispatcher = Dispatcher.CurrentDispatcher;
            SystemEvents.PowerModeChanged += (_, _) => dispatcher.BeginInvoke(Restart);
        }
        Listeners.Add(listener);
        if (Listeners.Count == 1)
            Restart();
    }

    public static void Remove(Action<TimeSpan> listener)
    {
        Listeners.Remove(listener);
        if (Listeners.Count == 0)
            Restart();
    }

    private static void Restart()
    {
        if (_screenRate)
        {
            CompositionTarget.Rendering -= OnScreenFrame;
            _screenRate = false;
        }
        _timer?.Stop();
        if (Listeners.Count == 0)
            return;

        if (OnBattery)
        {
            if (_timer is null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
                _timer.Tick += (_, _) => Tick();
            }
            _timer.Start();
        }
        else
        {
            _screenRate = true;
            CompositionTarget.Rendering += OnScreenFrame;
        }
    }

    private static void OnScreenFrame(object? sender, EventArgs e)
    {
        // WPF can raise this twice for one frame
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastScreenTime)
            return;
        _lastScreenTime = now;
        Tick();
    }

    private static void Tick()
    {
        var now = Clock.Elapsed;
        // A listener may remove itself while being called
        foreach (var listener in Listeners.ToArray())
            listener(now);
    }
}
