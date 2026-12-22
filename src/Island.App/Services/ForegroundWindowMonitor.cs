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
    private bool _disposed;

    public event EventHandler<IntPtr>? ForegroundWindowChanged;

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
        if (eventType == NativeMethods.EVENT_SYSTEM_FOREGROUND && hwnd != IntPtr.Zero)
        {
            ForegroundWindowChanged?.Invoke(this, hwnd);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
