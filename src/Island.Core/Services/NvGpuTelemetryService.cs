using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Island.Core.Services;

public sealed record NvidiaGpuReading(
    bool Available,
    string Name,
    double UtilizationPercent,
    double TemperatureCelsius,
    double VramUsedMb,
    double VramTotalMb,
    double ClockMhz,
    double PowerWatts,
    string Source)
{
    public static NvidiaGpuReading Unavailable { get; } = new(
        false, string.Empty, 0, 0, 0, 0, 0, 0, "Unavailable");
}

/// <summary>
/// Non-elevated NVIDIA GPU telemetry probe using nvidia-smi with strict rate-limiting (min 3s cache)
/// and non-blocking asynchronous background refresh so UI sampling never stalls.
/// </summary>
public sealed class NvGpuTelemetryService
{
    private readonly object _sync = new();
    private NvidiaGpuReading _cached = NvidiaGpuReading.Unavailable;
    private DateTimeOffset _lastAttemptUtc = DateTimeOffset.MinValue;
    private int _refreshInFlight;
    private bool _nvidiaSmiMissing;
    private string? _nvidiaSmiPath;

    public NvidiaGpuReading GetCachedAndTriggerRefreshIfStale(TimeSpan? minInterval = null)
    {
        var interval = minInterval ?? TimeSpan.FromSeconds(3.5);
        bool shouldRefresh = false;

        lock (_sync)
        {
            if (!_nvidiaSmiMissing && (DateTimeOffset.UtcNow - _lastAttemptUtc) >= interval)
            {
                if (Interlocked.CompareExchange(ref _refreshInFlight, 1, 0) == 0)
                {
                    _lastAttemptUtc = DateTimeOffset.UtcNow;
                    shouldRefresh = true;
                }
            }
        }

        if (shouldRefresh)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var reading = QueryNvidiaSmiSync();
                    lock (_sync)
                    {
                        _cached = reading;
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _refreshInFlight, 0);
                }
            });
        }

        lock (_sync) return _cached;
    }

    private NvidiaGpuReading QueryNvidiaSmiSync()
    {
        try
        {
            _nvidiaSmiPath ??= ResolveNvidiaSmiPath();
            if (string.IsNullOrWhiteSpace(_nvidiaSmiPath))
            {
                _nvidiaSmiMissing = true;
                return NvidiaGpuReading.Unavailable;
            }

            var psi = new ProcessStartInfo
            {
                FileName = _nvidiaSmiPath,
                Arguments = "--query-gpu=name,utilization.gpu,temperature.gpu,memory.used,memory.total,clocks.current.graphics,power.draw --format=csv,noheader,nounits",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null)
                return NvidiaGpuReading.Unavailable;

            if (!proc.WaitForExit(1400))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return NvidiaGpuReading.Unavailable;
            }

            if (proc.ExitCode != 0)
                return NvidiaGpuReading.Unavailable;

            var output = proc.StandardOutput.ReadToEnd();
            return ParseNvidiaSmiCsv(output);
        }
        catch
        {
            return NvidiaGpuReading.Unavailable;
        }
    }

    public static NvidiaGpuReading ParseNvidiaSmiCsv(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return NvidiaGpuReading.Unavailable;

        var firstLine = output
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(firstLine))
            return NvidiaGpuReading.Unavailable;

        var parts = firstLine.Split(',').Select(p => p.Trim()).ToArray();
        if (parts.Length < 7)
            return NvidiaGpuReading.Unavailable;

        static double ParseSafe(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Contains("N/A", StringComparison.OrdinalIgnoreCase))
                return 0;
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? v
                : 0;
        }

        string name = parts[0];
        double util = Math.Clamp(ParseSafe(parts[1]), 0, 100);
        double temp = ParseSafe(parts[2]);
        double vramUsed = Math.Max(0, ParseSafe(parts[3]));
        double vramTotal = Math.Max(0, ParseSafe(parts[4]));
        double clockMhz = Math.Max(0, ParseSafe(parts[5]));
        double powerW = Math.Max(0, ParseSafe(parts[6]));

        return new NvidiaGpuReading(
            Available: !string.IsNullOrWhiteSpace(name),
            Name: name,
            UtilizationPercent: Math.Round(util, 1),
            TemperatureCelsius: Math.Round(temp, 1),
            VramUsedMb: Math.Round(vramUsed, 0),
            VramTotalMb: Math.Round(vramTotal, 0),
            ClockMhz: Math.Round(clockMhz, 0),
            PowerWatts: Math.Round(powerW, 1),
            Source: "nvidia-smi (NVML)");
    }

    private static string? ResolveNvidiaSmiPath()
    {
        var system32 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
        if (File.Exists(system32))
            return system32;

        var nvsmiProgramFiles = @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe";
        if (File.Exists(nvsmiProgramFiles))
            return nvsmiProgramFiles;

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "nvidia-smi.exe");
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
