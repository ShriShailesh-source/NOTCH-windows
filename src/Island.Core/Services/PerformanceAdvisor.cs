using Island.Core.Models;

namespace Island.Core.Services;

public sealed record PerformanceObservation(
    string Code,
    string Severity,
    string Headline,
    string Detail,
    DateTimeOffset ObservedAtUtc);

/// <summary>
/// Derives restrained, factual hardware health observations exclusively from genuine sensor snapshots.
/// Never invents alerts or thermal throttling without threshold evidence.
/// </summary>
public sealed class PerformanceAdvisor
{
    private readonly Dictionary<string, DateTimeOffset> _cooldowns = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<PerformanceObservation> Evaluate(SystemMetricsSnapshot metrics, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var results = new List<PerformanceObservation>();

        if (metrics.RamTotalBytes > 0 && metrics.RamPercent >= 86)
        {
            results.Add(new PerformanceObservation(
                "MEM_PRESSURE",
                metrics.RamPercent >= 92 ? "Warning" : "Notice",
                "High memory pressure",
                $"RAM at {metrics.RamPercent:F0}% ({MetricsFormatter.FormatBytesToGb(metrics.RamUsedBytes)} / {MetricsFormatter.FormatBytesToGb(metrics.RamTotalBytes)})",
                now));
        }

        if (metrics.IsGpuAvailable && metrics.IsGpuTemperatureAvailable && metrics.GpuTemperatureCelsius >= 86)
        {
            results.Add(new PerformanceObservation(
                "GPU_THERMAL",
                metrics.GpuTemperatureCelsius >= 91 ? "Warning" : "Notice",
                "Elevated GPU temperature",
                $"{metrics.GpuName} at {metrics.GpuTemperatureCelsius:F0}°C",
                now));
        }

        if (metrics.IsGpuAvailable && metrics.IsVramAvailable && metrics.VramTotalMb > 0)
        {
            double vramPct = (metrics.VramUsedMb / metrics.VramTotalMb) * 100.0;
            if (vramPct >= 90)
            {
                results.Add(new PerformanceObservation(
                    "VRAM_HIGH",
                    "Notice",
                    "VRAM near capacity",
                    $"{metrics.VramUsedMb:F0} / {metrics.VramTotalMb:F0} MB ({vramPct:F0}%)",
                    now));
            }
        }

        if (metrics.CpuPercent >= 92)
        {
            results.Add(new PerformanceObservation(
                "CPU_HIGH",
                "Notice",
                "High CPU load",
                $"CPU utilisation at {metrics.CpuPercent:F0}% across {Math.Max(1, metrics.LogicalProcessorCount)} threads",
                now));
        }

        if (metrics.DiskTotalGb > 0 && metrics.DiskFreeGb <= 15)
        {
            results.Add(new PerformanceObservation(
                "DISK_LOW",
                "Notice",
                "Low system drive space",
                $"{metrics.SystemDriveLabel} has {metrics.DiskFreeGb:F1} GB free",
                now));
        }

        if (metrics.IsBatteryPresent && !metrics.PowerLineOnline && metrics.BatteryPercent <= 20)
        {
            results.Add(new PerformanceObservation(
                "BATTERY_LOW",
                metrics.BatteryPercent <= 10 ? "Warning" : "Notice",
                "Battery running low",
                $"{metrics.BatteryPercent}% remaining on battery power",
                now));
        }

        return results;
    }

    public IReadOnlyList<PerformanceObservation> FilterWithCooldown(
        IReadOnlyList<PerformanceObservation> observations,
        TimeSpan? cooldown = null)
    {
        var window = cooldown ?? TimeSpan.FromMinutes(10);
        var now = DateTimeOffset.UtcNow;
        var fresh = new List<PerformanceObservation>();

        foreach (var obs in observations)
        {
            if (_cooldowns.TryGetValue(obs.Code, out var last) && (now - last) < window)
                continue;
            _cooldowns[obs.Code] = now;
            fresh.Add(obs);
        }

        return fresh;
    }
}
