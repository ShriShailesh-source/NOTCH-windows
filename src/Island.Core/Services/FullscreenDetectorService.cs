using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Island.Core.Interop;
using Island.Core.Models;

namespace Island.Core.Services;

public readonly record struct FullscreenDetectionResult(
    bool IsGameFullscreen,
    bool IsVideoOrAppFullscreen,
    string Reason)
{
    public bool ShouldHide(bool hideInGames, bool hideInFullscreen)
        => (hideInGames && IsGameFullscreen) || (hideInFullscreen && IsVideoOrAppFullscreen);
}

/// <summary>
/// Distinguishes normal maximized desktop apps (Chrome, VS Code, Explorer — even with Windows Taskbar Auto-Hide)
/// from true fullscreen apps (F11 Chrome/YouTube, video players) and D3D/exclusive games.
/// </summary>
public sealed class FullscreenDetectorService
{
    private enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    private static readonly string[] IgnoredShellClasses =
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow",
        "Shell_InputSwitchTopLevelWindow",
        "TaskListThumbnailWnd"
    };

    public FullscreenDetectionResult Detect(IntPtr ownWindowHandle)
    {
        bool d3dExclusive = false;
        bool busyOrPresentation = false;

        try
        {
            if (SHQueryUserNotificationState(out var qState) == 0)
            {
                d3dExclusive = qState == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;
                // QUNS_BUSY (2) fires transiently on desktop UI transitions and is NOT fullscreen;
                // treat only QUNS_PRESENTATION_MODE (4) and exclusive D3D (3) as shell fullscreen signals.
                busyOrPresentation = qState == QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
            }
        }
        catch
        {
            // Ignore shell query failures
        }

        if (d3dExclusive)
            return new FullscreenDetectionResult(true, false, "D3D Exclusive Fullscreen");

        bool coversMonitor = false;
        string foregroundPath = string.Empty;
        try
        {
            IntPtr fg = NativeMethods.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != ownWindowHandle &&
                NativeMethods.GetWindowRect(fg, out var wndRect))
            {
                IntPtr hMon = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
                var monInfo = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
                if (hMon != IntPtr.Zero && NativeMethods.GetMonitorInfo(hMon, ref monInfo))
                {
                    var sb = new StringBuilder(128);
                    _ = NativeMethods.GetClassName(fg, sb, sb.Capacity);
                    var className = sb.ToString();
                    long style = NativeMethods.GetWindowLongPtr(fg, NativeMethods.GWL_STYLE).ToInt64();

                    var winBounds = new PixelRect(wndRect.Left, wndRect.Top, wndRect.Right, wndRect.Bottom);
                    var monBounds = new PixelRect(monInfo.rcMonitor.Left, monInfo.rcMonitor.Top, monInfo.rcMonitor.Right, monInfo.rcMonitor.Bottom);
                    coversMonitor = EvaluateForegroundWindowCoversMonitor(winBounds, monBounds, className, style);
                    if (coversMonitor)
                        foregroundPath = TryGetProcessPath(fg);
                }
            }
        }
        catch
        {
            coversMonitor = false;
        }

        if (busyOrPresentation || coversMonitor)
        {
            bool isGame = coversMonitor && (LooksLikeGameProcess(foregroundPath) || IsKnownToWindowsAsGame(foregroundPath));
            return new FullscreenDetectionResult(
                IsGameFullscreen: isGame,
                IsVideoOrAppFullscreen: !isGame,
                Reason: isGame ? "Game Fullscreen" : coversMonitor ? "Borderless / App Fullscreen" : "Shell Presentation / Busy");
        }

        return new FullscreenDetectionResult(false, false, "Desktop");
    }

    private static readonly string[] GameFolders =
    {
        @"\steamapps\common\", @"\Epic Games\", @"\Riot Games\", @"\XboxGames\", @"\GOG Galaxy\Games\",
        @"\EA Games\", @"\Ubisoft Game Launcher\games\", @"\Rockstar Games\", @"\Roblox\", @"\.minecraft\"
    };

    public static bool LooksLikeGameProcess(string? executablePath)
        => !string.IsNullOrEmpty(executablePath) &&
           GameFolders.Any(f => executablePath.Contains(f, StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> _windowsGames = new(StringComparer.OrdinalIgnoreCase);
    private static DateTime _windowsGamesReadUtc = DateTime.MinValue;

    /// <summary>True when Windows' Game Bar has already recorded this program as a game.</summary>
    private static bool IsKnownToWindowsAsGame(string executablePath)
    {
        if (string.IsNullOrEmpty(executablePath))
            return false;

        if (DateTime.UtcNow - _windowsGamesReadUtc > TimeSpan.FromMinutes(5))
        {
            _windowsGamesReadUtc = DateTime.UtcNow;
            var games = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
                foreach (var name in root?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    using var child = root!.OpenSubKey(name);
                    if (child?.GetValue("MatchedExeFullPath") is string path)
                        games.Add(path);
                }
            }
            catch
            {
                // Without the list, the game folder names still apply.
            }
            _windowsGames = games;
        }

        return _windowsGames.Contains(executablePath);
    }

    private static string TryGetProcessPath(IntPtr window)
    {
        try
        {
            _ = GetWindowThreadProcessId(window, out uint pid);
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.MainModule?.FileName ?? string.Empty;
        }
        catch
        {
            return string.Empty; // Elevated or protected processes can't be inspected.
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public bool IsForegroundFullscreen(IntPtr ownWindowHandle)
        => Detect(ownWindowHandle).ShouldHide(hideInGames: true, hideInFullscreen: true);

    /// <summary>
    /// Normal maximized desktop windows (even on Auto-Hide Taskbar systems where rcWork == rcMonitor)
    /// carry standard overlapped frame styles (WS_MAXIMIZE | WS_THICKFRAME) and DWM resize borders extending beyond the monitor.
    /// True fullscreen windows strip those frame styles and fit flush to the monitor edges.
    /// </summary>
    public static bool EvaluateForegroundWindowCoversMonitor(
        PixelRect windowBounds,
        PixelRect monitorBounds,
        string? windowClassName,
        long windowStyle = 0)
    {
        if (!string.IsNullOrWhiteSpace(windowClassName))
        {
            foreach (var ignored in IgnoredShellClasses)
            {
                if (string.Equals(windowClassName, ignored, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }

        if (monitorBounds.Width <= 0 || monitorBounds.Height <= 0)
            return false;

        // Standard maximized desktop app (Chrome, VS Code, Explorer) even with Windows Taskbar Auto-Hide
        bool hasMaximizedFrame = (windowStyle & (NativeMethods.WS_MAXIMIZE | NativeMethods.WS_THICKFRAME))
            == (NativeMethods.WS_MAXIMIZE | NativeMethods.WS_THICKFRAME);
        if (hasMaximizedFrame)
            return false;

        // DWM invisible resize frame overhanging all 4 monitor edges with caption bar
        bool hasDwmOverhang = windowBounds.Left <= monitorBounds.Left - 5 &&
                              windowBounds.Top <= monitorBounds.Top - 5 &&
                              windowBounds.Right >= monitorBounds.Right + 5 &&
                              (windowStyle & NativeMethods.WS_CAPTION) != 0;
        if (hasDwmOverhang)
            return false;

        // Tolerance of 2px handles DPI rounding on true fullscreen surfaces (F11 YouTube, borderless games)
        return windowBounds.Left <= monitorBounds.Left + 2 &&
               windowBounds.Top <= monitorBounds.Top + 2 &&
               windowBounds.Right >= monitorBounds.Right - 2 &&
               windowBounds.Bottom >= monitorBounds.Bottom - 2;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);
}
