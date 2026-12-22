using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Island.Core.Interop;
using Island.Core.Models;

namespace Island.Core.Services;

public sealed class SystemMonitorService : IDisposable
{
    private ulong _prevIdleTime;
    private ulong _prevKernelTime;
    private ulong _prevUserTime;
    private bool _hasPrevCpuSample;

    private long _prevNetBytesRecv;
    private long _prevNetBytesSent;
    private DateTimeOffset _prevNetSampleUtc;
    private bool _hasPrevNetSample;

    private bool _thermalChecked;
    private bool _thermalSupported;

    private bool _pdhInitAttempted;
    private IntPtr _pdhQuery = IntPtr.Zero;
    private IntPtr _pdhDiskCounter = IntPtr.Zero;
    private IntPtr _pdhGpuCounter = IntPtr.Zero;
    private IntPtr _pdhCpuFreqCounter = IntPtr.Zero;
    private IntPtr _pdhCpuPerfCounter = IntPtr.Zero;
    private bool _pdhPrimed;

    private readonly NvGpuTelemetryService _nvGpuService = new();
    private DateTimeOffset _lastDiskSpaceSampleUtc = DateTimeOffset.MinValue;
    private (double FreeGb, double TotalGb, string Label) _cachedDiskSpace = (0, 0, "C:\\");

    private bool? _lastPowerOnline;
    private int? _lastBatteryPercent;
    private bool _lowBatteryNotified;

    private readonly Queue<double> _cpuHistory = new(24);
    private readonly Queue<double> _netHistory = new(24);
    private readonly Queue<double> _gpuHistory = new(24);

    private readonly object _sync = new();

    public event EventHandler<SystemMetricsSnapshot>? MetricsUpdated;
    public event EventHandler<(bool PowerOnline, int BatteryPercent, bool IsCharging)>? PowerStateChanged;
    public event EventHandler<int>? LowBatteryThresholdCrossed;

    public SystemMonitorService()
    {
        TryReadCpuTimes(out _prevIdleTime, out _prevKernelTime, out _prevUserTime, out _hasPrevCpuSample);
        TryReadNetworkTotals(out _prevNetBytesRecv, out _prevNetBytesSent);
        _prevNetSampleUtc = DateTimeOffset.UtcNow;
        _hasPrevNetSample = true;
    }

    public SystemMetricsSnapshot Sample(bool includeThermalProbe = true)
    {
        lock (_sync)
        {
            double cpuPercent = SampleCpuPercent();
            var (ramPercent, ramUsed, ramTotal) = SampleMemory();
            var (hasBattery, batteryPct, isCharging, powerOnline) = SamplePower();
            var (downRate, upRate) = SampleNetworkRates();

            bool tempAvailable = false;
            double tempC = 0;
            string tempSource = "Unavailable";

            if (includeThermalProbe)
            {
                (tempAvailable, tempC, tempSource) = SampleThermalZoneSafe();
            }

            var (diskAvail, diskBytesSec, pdhGpuAvail, pdhGpuPct, cpuFreqAvail, cpuFreqGhz) = includeThermalProbe
                ? SamplePdhMetricsSafe()
                : (false, 0.0, false, 0.0, false, 0.0);

            var (diskFreeGb, diskTotalGb, driveLabel) = SampleSystemDriveSpaceCached();
            var nvGpu = includeThermalProbe
                ? _nvGpuService.GetCachedAndTriggerRefreshIfStale()
                : NvidiaGpuReading.Unavailable;

            bool finalGpuAvail = nvGpu.Available || pdhGpuAvail;
            double finalGpuPct = nvGpu.Available ? nvGpu.UtilizationPercent : pdhGpuPct;
            string gpuSource = nvGpu.Available ? nvGpu.Source : (pdhGpuAvail ? "Windows PDH GPU" : "Unavailable");

            if (_cpuHistory.Count >= 24) _cpuHistory.Dequeue();
            _cpuHistory.Enqueue(cpuPercent);
            if (_netHistory.Count >= 24) _netHistory.Dequeue();
            _netHistory.Enqueue(downRate);
            if (_gpuHistory.Count >= 24) _gpuHistory.Dequeue();
            _gpuHistory.Enqueue(finalGpuPct);

            var snapshot = new SystemMetricsSnapshot
            {
                CpuPercent = cpuPercent,
                RamPercent = ramPercent,
                RamUsedBytes = ramUsed,
                RamTotalBytes = ramTotal,
                IsBatteryPresent = hasBattery,
                BatteryPercent = batteryPct,
                IsCharging = isCharging,
                PowerLineOnline = powerOnline,
                NetworkDownBytesPerSec = downRate,
                NetworkUpBytesPerSec = upRate,
                IsTemperatureAvailable = tempAvailable,
                CpuTemperatureCelsius = tempC,
                TemperatureSource = tempSource,
                IsDiskAvailable = diskAvail,
                DiskBytesPerSec = diskBytesSec,
                DiskFreeGb = diskFreeGb,
                DiskTotalGb = diskTotalGb,
                SystemDriveLabel = driveLabel,
                IsGpuAvailable = finalGpuAvail,
                GpuPercent = finalGpuPct,
                GpuName = nvGpu.Available ? nvGpu.Name : string.Empty,
                IsGpuTemperatureAvailable = nvGpu.Available && nvGpu.TemperatureCelsius > 0,
                GpuTemperatureCelsius = nvGpu.TemperatureCelsius,
                IsVramAvailable = nvGpu.Available && nvGpu.VramTotalMb > 0,
                VramUsedMb = nvGpu.VramUsedMb,
                VramTotalMb = nvGpu.VramTotalMb,
                IsGpuClockAvailable = nvGpu.Available && nvGpu.ClockMhz > 0,
                GpuClockMhz = nvGpu.ClockMhz,
                IsGpuPowerAvailable = nvGpu.Available && nvGpu.PowerWatts > 0,
                GpuPowerWatts = nvGpu.PowerWatts,
                GpuTelemetrySource = gpuSource,
                LogicalProcessorCount = Environment.ProcessorCount,
                IsCpuFrequencyAvailable = cpuFreqAvail,
                CpuFrequencyGHz = cpuFreqGhz,
                IsBatteryHealthAvailable = false,
                BatteryHealthPercent = 0,
                IsFanSpeedAvailable = false,
                FanSpeedRpm = 0,
                CpuHistory = _cpuHistory.ToArray(),
                NetworkDownHistory = _netHistory.ToArray(),
                GpuHistory = _gpuHistory.ToArray(),
                TimestampUtc = DateTimeOffset.UtcNow
            };

            CheckPowerEvents(hasBattery, batteryPct, isCharging, powerOnline);
            MetricsUpdated?.Invoke(this, snapshot);
            return snapshot;
        }
    }

    public void CheckPowerOnly()
    {
        lock (_sync)
        {
            var (hasBattery, batteryPct, isCharging, powerOnline) = SamplePower();
            CheckPowerEvents(hasBattery, batteryPct, isCharging, powerOnline);
        }
    }

    private (double FreeGb, double TotalGb, string Label) SampleSystemDriveSpaceCached()
    {
        var now = DateTimeOffset.UtcNow;
        if ((now - _lastDiskSpaceSampleUtc).TotalSeconds < 15 && _cachedDiskSpace.TotalGb > 0)
            return _cachedDiskSpace;

        _lastDiskSpaceSampleUtc = now;
        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var drive = new DriveInfo(root);
            if (drive.IsReady)
            {
                double freeGb = Math.Round(drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 1);
                double totalGb = Math.Round(drive.TotalSize / (1024.0 * 1024.0 * 1024.0), 1);
                _cachedDiskSpace = (freeGb, totalGb, drive.Name);
            }
        }
        catch
        {
            // Ignore drive access restrictions
        }

        return _cachedDiskSpace;
    }

    private (bool DiskOk, double DiskBytesSec, bool GpuOk, double GpuPercent, bool CpuFreqOk, double CpuFreqGhz) SamplePdhMetricsSafe()
    {
        try
        {
            if (!_pdhInitAttempted)
            {
                _pdhInitAttempted = true;
                if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) == 0 && _pdhQuery != IntPtr.Zero)
                {
                    if (PdhAddEnglishCounterW(_pdhQuery, @"\PhysicalDisk(_Total)\Disk Bytes/sec", IntPtr.Zero, out _pdhDiskCounter) != 0)
                        _pdhDiskCounter = IntPtr.Zero;

                    if (PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*engtype_3D*)\Utilization Percentage", IntPtr.Zero, out _pdhGpuCounter) != 0)
                        _pdhGpuCounter = IntPtr.Zero;

                    if (PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out _pdhCpuFreqCounter) != 0)
                        _pdhCpuFreqCounter = IntPtr.Zero;

                    if (PdhAddEnglishCounterW(_pdhQuery, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out _pdhCpuPerfCounter) != 0)
                        _pdhCpuPerfCounter = IntPtr.Zero;

                    PdhCollectQueryData(_pdhQuery);
                    _pdhPrimed = true;
                }
                return (false, 0, false, 0, false, 0);
            }

            if (_pdhQuery == IntPtr.Zero || !_pdhPrimed)
                return (false, 0, false, 0, false, 0);

            if (PdhCollectQueryData(_pdhQuery) != 0)
                return (false, 0, false, 0, false, 0);

            bool diskOk = false;
            double diskBytes = 0;
            if (_pdhDiskCounter != IntPtr.Zero &&
                PdhGetFormattedCounterValue(_pdhDiskCounter, PDH_FMT_DOUBLE, out _, out var diskVal) == 0 &&
                diskVal.CStatus == 0)
            {
                diskOk = true;
                diskBytes = Math.Max(0, diskVal.doubleValue);
            }

            bool cpuFreqOk = false;
            double cpuFreqGhz = 0;
            if (_pdhCpuFreqCounter != IntPtr.Zero &&
                PdhGetFormattedCounterValue(_pdhCpuFreqCounter, PDH_FMT_DOUBLE, out _, out var baseMhzVal) == 0 &&
                baseMhzVal.CStatus == 0 && baseMhzVal.doubleValue > 0)
            {
                double perfPct = 100.0;
                if (_pdhCpuPerfCounter != IntPtr.Zero &&
                    PdhGetFormattedCounterValue(_pdhCpuPerfCounter, PDH_FMT_DOUBLE, out _, out var perfVal) == 0 &&
                    perfVal.CStatus == 0 && perfVal.doubleValue > 0)
                {
                    perfPct = perfVal.doubleValue;
                }
                cpuFreqGhz = Math.Round((baseMhzVal.doubleValue * (perfPct / 100.0)) / 1000.0, 2);
                cpuFreqOk = cpuFreqGhz > 0.1;
            }

            bool gpuOk = false;
            double gpuSum = 0;
            if (_pdhGpuCounter != IntPtr.Zero)
            {
                uint bufSize = 0;
                uint itemCount = 0;
                int status = PdhGetFormattedCounterArrayW(_pdhGpuCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, IntPtr.Zero);
                if ((uint)status == 0x800007D2 && bufSize > 0 && bufSize < 262144) // PDH_MORE_DATA
                {
                    IntPtr mem = Marshal.AllocHGlobal((int)bufSize);
                    try
                    {
                        if (PdhGetFormattedCounterArrayW(_pdhGpuCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, mem) == 0 && itemCount > 0)
                        {
                            int itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                            for (int i = 0; i < itemCount; i++)
                            {
                                var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(IntPtr.Add(mem, i * itemSize));
                                if (item.FmtValue.CStatus == 0)
                                    gpuSum += Math.Max(0, item.FmtValue.doubleValue);
                            }
                            gpuOk = true;
                            gpuSum = Math.Clamp(gpuSum, 0, 100);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(mem);
                    }
                }
            }

            return (diskOk, diskBytes, gpuOk, Math.Round(gpuSum, 1), cpuFreqOk, cpuFreqGhz);
        }
        catch
        {
            return (false, 0, false, 0, false, 0);
        }
    }

    private void CheckPowerEvents(bool hasBattery, int batteryPct, bool isCharging, bool powerOnline)
    {
        if (_lastPowerOnline.HasValue && _lastPowerOnline.Value != powerOnline)
        {
            PowerStateChanged?.Invoke(this, (powerOnline, batteryPct, isCharging));
        }

        if (hasBattery && !powerOnline && batteryPct <= 20)
        {
            if (!_lowBatteryNotified && (!_lastBatteryPercent.HasValue || _lastBatteryPercent.Value > 20))
            {
                _lowBatteryNotified = true;
                LowBatteryThresholdCrossed?.Invoke(this, batteryPct);
            }
        }
        else if (powerOnline || batteryPct > 25)
        {
            _lowBatteryNotified = false;
        }

        _lastPowerOnline = powerOnline;
        _lastBatteryPercent = batteryPct;
    }

    private double SampleCpuPercent()
    {
        if (!TryReadCpuTimes(out var idle, out var kernel, out var user, out bool ok) || !ok)
            return 0;

        if (!_hasPrevCpuSample)
        {
            _prevIdleTime = idle;
            _prevKernelTime = kernel;
            _prevUserTime = user;
            _hasPrevCpuSample = true;
            return 0;
        }

        ulong idleDiff = idle >= _prevIdleTime ? idle - _prevIdleTime : 0;
        ulong kernelDiff = kernel >= _prevKernelTime ? kernel - _prevKernelTime : 0;
        ulong userDiff = user >= _prevUserTime ? user - _prevUserTime : 0;

        _prevIdleTime = idle;
        _prevKernelTime = kernel;
        _prevUserTime = user;

        ulong totalSys = kernelDiff + userDiff;
        if (totalSys == 0)
            return 0;

        double busy = (double)(totalSys - Math.Min(idleDiff, totalSys)) / totalSys * 100.0;
        return Math.Clamp(busy, 0.0, 100.0);
    }

    private static bool TryReadCpuTimes(out ulong idle, out ulong kernel, out ulong user, out bool success)
    {
        if (NativeMethods.GetSystemTimes(out var fIdle, out var fKernel, out var fUser))
        {
            idle = fIdle.ToUInt64();
            kernel = fKernel.ToUInt64();
            user = fUser.ToUInt64();
            success = true;
            return true;
        }

        idle = kernel = user = 0;
        success = false;
        return false;
    }

    private static (double RamPercent, ulong UsedBytes, ulong TotalBytes) SampleMemory()
    {
        var mem = new NativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>()
        };

        if (!NativeMethods.GlobalMemoryStatusEx(ref mem) || mem.ullTotalPhys == 0)
            return (0, 0, 0);

        ulong used = mem.ullTotalPhys >= mem.ullAvailPhys ? mem.ullTotalPhys - mem.ullAvailPhys : 0;
        double pct = (double)used / mem.ullTotalPhys * 100.0;
        return (Math.Clamp(pct, 0, 100), used, mem.ullTotalPhys);
    }

    private static (bool HasBattery, int Percent, bool IsCharging, bool PowerOnline) SamplePower()
    {
        if (!NativeMethods.GetSystemPowerStatus(out var status))
            return (false, 0, false, true);

        bool noBattery = (status.BatteryFlag & 128) != 0 || status.BatteryLifePercent == 255;
        bool isCharging = (status.BatteryFlag & 8) != 0;
        bool powerOnline = status.ACLineStatus == 1;
        int pct = noBattery ? 0 : Math.Clamp((int)status.BatteryLifePercent, 0, 100);

        return (!noBattery, pct, isCharging, powerOnline);
    }

    private (double DownBytesPerSec, double UpBytesPerSec) SampleNetworkRates()
    {
        var now = DateTimeOffset.UtcNow;
        TryReadNetworkTotals(out long recv, out long sent);

        if (!_hasPrevNetSample)
        {
            _prevNetBytesRecv = recv;
            _prevNetBytesSent = sent;
            _prevNetSampleUtc = now;
            _hasPrevNetSample = true;
            return (0, 0);
        }

        double elapsed = (now - _prevNetSampleUtc).TotalSeconds;
        long dRecv = recv >= _prevNetBytesRecv ? recv - _prevNetBytesRecv : 0;
        long dSent = sent >= _prevNetBytesSent ? sent - _prevNetBytesSent : 0;

        _prevNetBytesRecv = recv;
        _prevNetBytesSent = sent;
        _prevNetSampleUtc = now;

        if (elapsed <= 0.05)
            return (0, 0);

        return (dRecv / elapsed, dSent / elapsed);
    }

    private static void TryReadNetworkTotals(out long totalRecv, out long totalSent)
    {
        totalRecv = 0;
        totalSent = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;
                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var stats = nic.GetIPStatistics();
                totalRecv += stats.BytesReceived;
                totalSent += stats.BytesSent;
            }
        }
        catch
        {
        }
    }

    private (bool Available, double Celsius, string Source) SampleThermalZoneSafe()
    {
        if (_thermalChecked && !_thermalSupported)
            return (false, 0, "Not exposed without elevated sensor driver");

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI",
                "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = searcher.Get();

            double maxCelsius = double.MinValue;
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    if (obj["CurrentTemperature"] is uint tenthsKelvin && tenthsKelvin > 2732)
                    {
                        double c = (tenthsKelvin / 10.0) - 273.15;
                        if (c is > 10 and < 125)
                            maxCelsius = Math.Max(maxCelsius, c);
                    }
                }
            }

            _thermalChecked = true;
            if (maxCelsius > double.MinValue)
            {
                _thermalSupported = true;
                return (true, Math.Round(maxCelsius, 1), "ACPI Thermal Zone");
            }

            _thermalSupported = false;
            return (false, 0, "Unavailable");
        }
        catch
        {
            _thermalChecked = true;
            _thermalSupported = false;
            return (false, 0, "Restricted (requires admin/hardware sensor)");
        }
    }

    public void Dispose()
    {
        if (_pdhQuery != IntPtr.Zero)
        {
            PdhCloseQuery(_pdhQuery);
            _pdhQuery = IntPtr.Zero;
        }
    }

    private const uint PDH_FMT_DOUBLE = 0x00000200;

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE
    {
        public uint CStatus;
        public double doubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr szName;
        public PDH_FMT_COUNTERVALUE FmtValue;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern int PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, out uint lpdwType, out PDH_FMT_COUNTERVALUE pValue);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, ref uint lpdwItemCount, IntPtr ItemBuffer);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr hQuery);
}
