namespace Island.Core.Models;

public sealed record SystemMetricsSnapshot
{
    public double CpuPercent { get; init; }
    public double RamPercent { get; init; }
    public ulong RamUsedBytes { get; init; }
    public ulong RamTotalBytes { get; init; }

    public bool IsBatteryPresent { get; init; }
    public int BatteryPercent { get; init; }
    public bool IsCharging { get; init; }
    public bool PowerLineOnline { get; init; }

    public double NetworkDownBytesPerSec { get; init; }
    public double NetworkUpBytesPerSec { get; init; }

    public bool IsTemperatureAvailable { get; init; }
    /// <summary>From a sensor somewhere on the board. Windows does not say where, so it is not called the CPU's.</summary>
    public double PcTemperatureCelsius { get; init; }
    public string TemperatureSource { get; init; } = "Unavailable";

    public bool IsDiskAvailable { get; init; }
    public double DiskBytesPerSec { get; init; }
    public double DiskFreeGb { get; init; }
    public double DiskTotalGb { get; init; }
    public string SystemDriveLabel { get; init; } = "C:\\";

    public bool IsGpuAvailable { get; init; }
    public double GpuPercent { get; init; }
    public string GpuName { get; init; } = string.Empty;
    public bool IsGpuTemperatureAvailable { get; init; }
    public double GpuTemperatureCelsius { get; init; }
    public bool IsVramAvailable { get; init; }
    public double VramUsedMb { get; init; }
    public double VramTotalMb { get; init; }
    public bool IsGpuClockAvailable { get; init; }
    public double GpuClockMhz { get; init; }
    public bool IsGpuPowerAvailable { get; init; }
    public double GpuPowerWatts { get; init; }
    public string GpuTelemetrySource { get; init; } = "Unavailable";

    public int LogicalProcessorCount { get; init; }
    public bool IsCpuFrequencyAvailable { get; init; }
    public double CpuFrequencyGHz { get; init; }

    public bool IsBatteryHealthAvailable { get; init; }
    public double BatteryHealthPercent { get; init; }

    public bool IsFanSpeedAvailable { get; init; }
    public int FanSpeedRpm { get; init; }

    public string MemoryPressureLabel => RamPercent switch
    {
        >= 90 => "Critical",
        >= 80 => "High",
        >= 68 => "Elevated",
        _ => "Normal"
    };

    public IReadOnlyList<double> CpuHistory { get; init; } = Array.Empty<double>();
    public IReadOnlyList<double> NetworkDownHistory { get; init; } = Array.Empty<double>();
    public IReadOnlyList<double> GpuHistory { get; init; } = Array.Empty<double>();

    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;

    public static SystemMetricsSnapshot Empty => new();
}

public static class MetricsFormatter
{
    public static string FormatBytesToGb(ulong bytes)
    {
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return $"{gb:0.0} GB";
    }

    public static string FormatBandwidth(double bytesPerSec)
    {
        if (bytesPerSec < 1024)
            return $"{bytesPerSec:0} B/s";
        double kb = bytesPerSec / 1024.0;
        if (kb < 1024)
            return $"{kb:0.0} KB/s";
        double mb = kb / 1024.0;
        return $"{mb:0.00} MB/s";
    }

    /// <summary>Says nothing about the speed when it could not be read.</summary>
    public static string DescribeDisk(SystemMetricsSnapshot snap)
    {
        var parts = new List<string>();
        if (snap.IsDiskAvailable) parts.Add(FormatBandwidth(snap.DiskBytesPerSec));
        if (snap.DiskTotalGb > 0) parts.Add($"{snap.DiskFreeGb:0} GB free");
        return parts.Count > 0 ? string.Join(" · ", parts) : "Unavailable";
    }

    public static string FormatTimeSpan(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }
}
