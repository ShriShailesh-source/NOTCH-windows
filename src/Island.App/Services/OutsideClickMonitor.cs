using System.Windows.Threading;
using Island.Core.Interop;

namespace Island.App.Services;

/// <summary>
/// Notices a click outside the island while a panel is open, and does nothing the rest of the time.
/// It looks at the mouse buttons instead of hooking the mouse: a hook makes Windows wait for this app
/// before it moves the pointer, so any slow moment here would make the pointer stutter.
/// </summary>
public sealed class OutsideClickMonitor : IDisposable
{
    private const int LookEveryMs = 25;

    private readonly Func<bool> _isButtonDown;
    private Timer? _timer;
    private bool _wasDown;

    public OutsideClickMonitor() : this(IsAnyButtonDown) { }

    internal OutsideClickMonitor(Func<bool> isButtonDown) => _isButtonDown = isButtonDown;

    public bool IsWatching => _timer is not null;

    /// <summary>Both callbacks run on the thread that called this.</summary>
    public void Start(Func<int, int, bool> isInsideScreenPoint, Action onOutsideClick)
    {
        if (_timer is not null)
            return;

        var owner = Dispatcher.CurrentDispatcher;
        _isButtonDown(); // forgets presses from before
        _wasDown = true; // a button still held from opening the panel is not a new click
        Timer? mine = null;
        mine = _timer = new Timer(_ =>
        {
            bool down = _isButtonDown();
            bool pressed = down && !_wasDown;
            _wasDown = down;
            if (!pressed || !NativeMethods.GetCursorPos(out var at))
                return;
            owner.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (ReferenceEquals(_timer, mine) && !isInsideScreenPoint(at.X, at.Y))
                    onOutsideClick();
            });
        }, null, LookEveryMs, LookEveryMs);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose() => Stop();

    // The low bit also reports a click that came and went between two looks
    private static bool IsAnyButtonDown()
        => (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8001) != 0
            | (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON) & 0x8001) != 0;
}
