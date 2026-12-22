using System.Runtime.InteropServices;
using Island.Core.Interop;
using Island.Core.Models;

namespace Island.Core.Services;

public sealed class DisplayMonitorService
{
    private const uint MONITORINFOF_PRIMARY = 1;

    public IReadOnlyList<DisplayMonitorInfo> GetMonitors()
    {
        var list = new List<DisplayMonitorInfo>();
        int index = 1;

        bool Callback(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeMethods.RECT lprcMonitor, IntPtr dwData)
        {
            var info = new NativeMethods.MONITORINFOEX
            {
                cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>()
            };

            if (NativeMethods.GetMonitorInfo(hMonitor, ref info))
            {
                uint dpiX = 96;
                try
                {
                    _ = NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out dpiX, out _);
                }
                catch
                {
                    dpiX = 96;
                }

                double scale = dpiX > 0 ? dpiX / 96.0 : 1.0;
                bool isPrimary = (info.dwFlags & MONITORINFOF_PRIMARY) != 0;
                var device = string.IsNullOrWhiteSpace(info.szDevice) ? $"DISPLAY{index}" : info.szDevice.TrimEnd('\0');
                var friendly = $"Display {index}";

                list.Add(new DisplayMonitorInfo(
                    DeviceName: device,
                    FriendlyName: friendly,
                    BoundsPx: new PixelRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
                    WorkAreaPx: new PixelRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
                    ScaleFactor: scale,
                    IsPrimary: isPrimary));

                index++;
            }

            return true;
        }

        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Callback, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to enumerate monitors.", ex);
        }

        if (list.Count == 0)
        {
            list.Add(new DisplayMonitorInfo(
                DeviceName: "PRIMARY",
                FriendlyName: "Primary Display",
                BoundsPx: new PixelRect(0, 0, 1920, 1080),
                WorkAreaPx: new PixelRect(0, 0, 1920, 1040),
                ScaleFactor: 1.0,
                IsPrimary: true));
        }

        return list;
    }

    public DisplayMonitorInfo ResolveTargetMonitor(string? selectedDeviceName)
    {
        var monitors = GetMonitors();
        if (!string.IsNullOrWhiteSpace(selectedDeviceName))
        {
            var match = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, selectedDeviceName, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
                return match;
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }
}
