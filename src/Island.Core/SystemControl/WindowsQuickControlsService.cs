using System.Diagnostics;
using System.Management;
using Island.Core.Services;

namespace Island.Core.SystemControl;

public sealed record DisplayBrightnessState(
    bool IsSupported,
    int? Percent,
    string StatusNote);

/// <summary>
/// Supported Windows Quick Controls (WMI laptop panel brightness with honest desktop monitor fallback
/// plus native ms-settings URIs for Bluetooth, Wi-Fi, Display, Sound, Battery, Night Light, and Capture).
/// Never fakes success if an OS operation is unsupported or denied.
/// </summary>
public sealed class WindowsQuickControlsService
{
    private const string NoBrightness = "This screen's brightness can't be changed from here";

    public DisplayBrightnessState GetBrightness()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = true");
            foreach (ManagementObject obj in searcher.Get())
            {
                if (obj["CurrentBrightness"] is byte b)
                    return new DisplayBrightnessState(true, b, $"{b}%");
            }
        }
        catch
        {
        }
        return new DisplayBrightnessState(false, null, NoBrightness);
    }

    /// <summary>Calls back when the screen brightness changes. Null where Windows doesn't report it.</summary>
    public IDisposable? WatchBrightness(Action<int> changed)
    {
        try
        {
            var watcher = new ManagementEventWatcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessEvent");
            watcher.EventArrived += (_, e) =>
            {
                if (e.NewEvent["Brightness"] is byte level)
                    changed(level);
            };
            watcher.Start();
            return watcher;
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Brightness changes are not reported on this screen: {ex.Message}");
            return null;
        }
    }

    public (bool Success, string Message) SetBrightness(int percent)
    {
        int clamped = Math.Clamp(percent, 5, 100);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = true");
            foreach (ManagementObject obj in searcher.Get())
            {
                obj.InvokeMethod("WmiSetBrightness", new object[] { 1u, (byte)clamped });
                return (true, $"Brightness {clamped}%");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Brightness change failed: {ex.Message}");
            return (false, NoBrightness);
        }
        return (false, NoBrightness);
    }

    public (bool Success, string Message) OpenSystemShortcut(string actionKey)
    {
        try
        {
            switch (actionKey.Trim().ToLowerInvariant())
            {
                case "display": return LaunchUri("ms-settings:display", "Display Settings");
                case "nightlight": return LaunchUri("ms-settings:nightlight", "Night Light");
                case "sound": return LaunchUri("ms-settings:sound", "Sound Settings");
                case "bluetooth": return LaunchUri("ms-settings:bluetooth", "Bluetooth");
                case "wifi": return LaunchUri("ms-settings:network-wifi", "Wi-Fi Settings");
                case "battery": return LaunchUri("ms-settings:powersleep", "Power & Battery");
                case "focus_assist": return LaunchUri("ms-settings:quiethours", "Focus Assist / Do Not Disturb");
                case "screenshot": return LaunchUri("ms-screenclip:", "Snipping Capture");
                case "downloads":
                    var dl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dl}\"") { UseShellExecute = true });
                    return (true, "Opened Downloads");
                case "explorer":
                    Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
                    return (true, "Opened File Explorer");
                default:
                    return (false, $"Unknown quick control: {actionKey}");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Quick control {actionKey} failed: {ex.Message}");
            return (false, "Couldn't open it");
        }
    }

    private static (bool, string) LaunchUri(string uri, string label)
    {
        Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        return (true, $"Opened {label}");
    }
}
