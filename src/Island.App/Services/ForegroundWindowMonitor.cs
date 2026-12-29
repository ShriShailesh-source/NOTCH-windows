using Island.Core.Interop;

namespace Island.App.Services;

/// <summary>
/// Event-driven Win32 foreground window tracker (EVENT_SYSTEM_FOREGROUND).
/// Ensures non-interfering Background mode drops behind newly focused apps (Chrome, VS Code, games)
/// and triggers immediate fullscreen evaluation on window switches without fast polling.
/// </summary>
public sealed class ForegroundWindowMonitor : IDisposable
{
    private readonly NativeMethods.WinEventDelegate _winEventProc;
    private IntPtr _hookHandle;
    private IntPtr _moveHook;
    private IntPtr _foreground;
    private bool _disposed;

    public event EventHandler<IntPtr>? ForegroundWindowChanged;

    /// <summary>The window in front moved or changed size, as when a video goes full screen. Can come in bursts.</summary>
    public event EventHandler? ForegroundWindowResized;

    public ForegroundWindowMonitor()
    {
        _winEventProc = OnWinEvent;
    }

    public void Start()
    {
        if (_disposed || _hookHandle != IntPtr.Zero)
            return;

        _hookHandle = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventProc,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT);
        FollowWindow(NativeMethods.GetForegroundWindow());
    }

    /// <summary>Makes sure the window that is in front now is the one being followed.</summary>
    public void Refresh()
    {
        IntPtr front = NativeMethods.GetForegroundWindow();
        if (_hookHandle != IntPtr.Zero && !_disposed && front != _foreground)
            FollowWindow(front);
    }

    // Only the app that owns the window in front is listened to, not the whole PC
    private void FollowWindow(IntPtr hwnd)
    {
        if (_moveHook != IntPtr.Zero)
            NativeMethods.UnhookWinEvent(_moveHook);
        _moveHook = IntPtr.Zero;
        _foreground = hwnd;
        if (hwnd == IntPtr.Zero)
            return;

        _ = NativeMethods.GetWindowThreadProcessId(hwnd, out uint process);
        if (process != 0 && process != Environment.ProcessId)
            _moveHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero,
                _winEventProc,
                process,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed)
            return;
        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND && hwnd != IntPtr.Zero)
        {
            FollowWindow(NativeMethods.GetForegroundWindow());
            ForegroundWindowChanged?.Invoke(this, hwnd);
        }
        else if (eventType == NativeMethods.EVENT_OBJECT_LOCATIONCHANGE && idObject == 0 && idChild == 0 && hwnd == NativeMethods.GetForegroundWindow())
        {
            ForegroundWindowResized?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_moveHook != IntPtr.Zero)
            NativeMethods.UnhookWinEvent(_moveHook);
        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
