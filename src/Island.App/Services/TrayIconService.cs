using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Island.App.Services;

/// <summary>
/// Pure Win32 Shell_NotifyIconW tray integration with a dark-glass WPF ContextMenu
/// (avoids loading System.Windows.Forms assemblies).
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_USER = 0x0400;
    private const int WM_TRAYICON = WM_USER + 101;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private HwndSource? _hwndSource;
    private readonly int _taskbarCreated = (int)RegisterWindowMessage("TaskbarCreated");

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);
    private IntPtr _iconHandle;
    private bool _added;
    private bool _disposed;
    private ContextMenu? _menu;

    public event EventHandler? ToggleIslandRequested;
    public event EventHandler? TogglePinRequested;
    public event EventHandler? OpenMediaRequested;
    public event EventHandler? OpenCalendarRequested;
    public event EventHandler? OpenSystemMonitorRequested;
    public event EventHandler? OpenLiveActivityRequested;
    public event EventHandler? OpenAgentActivityRequested;
    public event EventHandler? OpenIntelligenceRequested;
    public event EventHandler? OpenCompanionRequested;
    public event EventHandler? OpenControlCentreRequested;
    public event EventHandler? OpenMiniToolsRequested;
    public event EventHandler? OpenFileDropRequested;
    public event EventHandler? OpenCommandCentreRequested;
    public event EventHandler? OpenWallpapersRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? ExitRequested;

    public void Initialize()
    {
        if (_disposed || _added) return;

        var parameters = new HwndSourceParameters("ISLAND_TrayHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
        _iconHandle = CreateCapsuleTrayIcon();

        var data = CreateNotifyIconData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        data.uCallbackMessage = WM_TRAYICON;
        data.hIcon = _iconHandle;
        data.szTip = "ISLAND — Dynamic Island for Windows";

        _added = Shell_NotifyIconW(NIM_ADD, ref data);
        BuildContextMenu();
    }

    public void UpdateTooltip(string tip)
    {
        if (!_added || _disposed || _hwndSource is null) return;
        var data = CreateNotifyIconData();
        data.uFlags = NIF_TIP;
        data.szTip = tip.Length > 127 ? tip[..127] : tip;
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private void BuildContextMenu()
    {
        var menu = new ContextMenu
        {
            Background = new SolidColorBrush(Color.FromRgb(16, 17, 22)),
            Foreground = new SolidColorBrush(Color.FromRgb(245, 245, 247)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(4)
        };

        MenuItem MakeItem(string header, Action action)
        {
            var item = new MenuItem
            {
                Header = header,
                Foreground = new SolidColorBrush(Color.FromRgb(242, 243, 246)),
                Padding = new Thickness(10, 6, 14, 6),
                FontSize = 12.5
            };
            item.Click += (_, _) => action();
            return item;
        }

        menu.Items.Add(MakeItem("Toggle Island", () => ToggleIslandRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Command Centre (Ctrl+Alt+Space)", () => OpenCommandCentreRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Pin / Unpin Above Windows", () => TogglePinRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Now Playing", () => OpenMediaRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Calendar", () => OpenCalendarRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("System Intelligence", () => OpenSystemMonitorRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Agent Intelligence", () => OpenAgentActivityRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Activity Radar & Memory", () => OpenIntelligenceRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Daily Companion", () => OpenCompanionRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Control Centre", () => OpenControlCentreRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Mini Tools", () => OpenMiniToolsRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("File Drop Shelf", () => OpenFileDropRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Focus Live Activity", () => OpenLiveActivityRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)) });
        menu.Items.Add(MakeItem("Desktop Wallpapers", () => OpenWallpapersRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(MakeItem("Settings", () => OpenSettingsRequested?.Invoke(this, EventArgs.Empty)));
        menu.Items.Add(new Separator { Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)) });
        menu.Items.Add(MakeItem("Quit ISLAND", () => ExitRequested?.Invoke(this, EventArgs.Empty)));

        _menu = menu;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreated && _added)
        {
            // Explorer restarted and forgot every tray icon.
            var data = CreateNotifyIconData();
            data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
            data.uCallbackMessage = WM_TRAYICON;
            data.hIcon = _iconHandle;
            data.szTip = "ISLAND — Dynamic Island for Windows";
            Shell_NotifyIconW(NIM_ADD, ref data);
        }
        else if (msg == WM_TRAYICON)
        {
            int mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == WM_LBUTTONUP)
            {
                ToggleIslandRequested?.Invoke(this, EventArgs.Empty);
                handled = true;
            }
            else if (mouseMsg is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                ShowContextMenu();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        if (_menu is null || _hwndSource is null) return;
        SetForegroundWindow(_hwndSource.Handle);
        _menu.IsOpen = true;
    }

    private NOTIFYICONDATAW CreateNotifyIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwndSource?.Handle ?? IntPtr.Zero,
        uID = 1
    };

    private static IntPtr CreateCapsuleTrayIcon()
    {
        // Render a crisp 32x32 capsule glyph using WPF and convert to HICON
        const int size = 32;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(12, 13, 17)),
                new Pen(new SolidColorBrush(Color.FromArgb(200, 232, 197, 176)), 1.6),
                new Rect(2, 9, 28, 14),
                7, 7);

            dc.DrawEllipse(
                new SolidColorBrush(Color.FromRgb(232, 197, 176)),
                null,
                new Point(10.5, 16),
                2.4, 2.4);

            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(242, 184, 198)),
                null,
                new Rect(15.5, 14.3, 9.5, 3.4),
                1.7, 1.7);
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        var pixels = new byte[size * size * 4];
        rtb.CopyPixels(pixels, size * 4, 0);

        IntPtr hBitmap = CreateBitmap(size, size, 1, 32, pixels);
        IntPtr hMask = CreateBitmap(size, size, 1, 1, new byte[size * size / 8]);

        var info = new ICONINFO
        {
            fIcon = true,
            hbmColor = hBitmap,
            hbmMask = hMask
        };

        IntPtr hIcon = CreateIconIndirect(ref info);
        DeleteObject(hBitmap);
        DeleteObject(hMask);
        return hIcon;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added && _hwndSource is not null)
        {
            var data = CreateNotifyIconData();
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _added = false;
        }

        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }

        _hwndSource?.Dispose();
        _hwndSource = null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);
}
