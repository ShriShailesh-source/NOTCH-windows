using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Island.App.Services;

/// <summary>
/// Installs a low-level Win32 mouse hook strictly while the Dynamic Island is expanded
/// (unhooked immediately on collapse for zero idle overhead) so clicking outside collapses gracefully.
/// </summary>
public sealed class OutsideClickMonitor : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    private LowLevelMouseProc? _proc;
    private IntPtr _hookId = IntPtr.Zero;
    private Func<int, int, bool>? _isInsideIsland;
    private Action? _onOutsideClick;

    public bool IsHooked => _hookId != IntPtr.Zero;

    public void Start(Func<int, int, bool> isInsideScreenPoint, Action onOutsideClick)
    {
        if (_hookId != IntPtr.Zero)
            return;

        _isInsideIsland = isInsideScreenPoint;
        _onOutsideClick = onOutsideClick;
        _proc = HookCallback;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr hMod = curModule is not null ? GetModuleHandleW(curModule.ModuleName) : IntPtr.Zero;

        _hookId = SetWindowsHookExW(WH_MOUSE_LL, _proc, hMod, 0);
    }

    public void Stop()
    {
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        _proc = null;
        _isInsideIsland = null;
        _onOutsideClick = null;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN)
            {
                var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                bool inside = _isInsideIsland?.Invoke(hookStruct.pt.X, hookStruct.pt.Y) ?? true;
                if (!inside)
                {
                    _onOutsideClick?.Invoke();
                }
            }
        }
        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    public void Dispose() => Stop();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);
}
