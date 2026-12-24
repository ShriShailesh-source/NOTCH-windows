using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Island.Core.Services;

namespace Island.Core.SystemControl;

public sealed record NetworkAdapterSummary(
    string AdapterName,
    string InterfaceType,
    bool IsUp,
    long LinkSpeedMbps,
    double DownloadKBps,
    double UploadKBps,
    string? WifiSsid,
    int? WifiSignalPercent,
    string ConnectionQuality);

public sealed record NetworkLatencyResult(
    bool Success,
    string Host,
    long? RoundtripMs,
    string StatusText,
    DateTimeOffset MeasuredUtc);

/// <summary>
/// Lightweight real-time network telemetry & on-demand ICMP check.
/// Never runs continuous background speed tests.
/// </summary>
public sealed class NetworkIntelligenceService
{
    private readonly object _sync = new();
    private long _prevRx;
    private long _prevTx;
    private DateTimeOffset _prevUtc;
    private bool _hasBaseline;
    private readonly Queue<double> _downloadHistoryKBps = new(24);
    private DateTimeOffset _lastWifiProbeUtc = DateTimeOffset.MinValue;
    private (string? Ssid, int? Signal) _cachedWifi = (null, null);
    private NetworkLatencyResult? _lastLatency;

    public NetworkLatencyResult? LastLatencyResult
    {
        get { lock (_sync) return _lastLatency; }
    }

    public IReadOnlyList<double> DownloadHistoryKBps
    {
        get { lock (_sync) return _downloadHistoryKBps.ToList(); }
    }

    public NetworkAdapterSummary SamplePrimaryAdapter()
    {
        var all = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
            .ToList();

        var active = all
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .OrderByDescending(n => n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
            .ThenByDescending(n => n.Speed)
            .FirstOrDefault() ?? all.FirstOrDefault();

        if (active is null)
        {
            return new NetworkAdapterSummary("No network adapter", "Disconnected", false, 0, 0, 0, null, null, "Offline");
        }

        long rxTotal = 0;
        long txTotal = 0;
        try
        {
            var stats = active.GetIPv4Statistics();
            rxTotal = stats.BytesReceived;
            txTotal = stats.BytesSent;
        }
        catch
        {
        }

        double downKBps = 0;
        double upKBps = 0;
        var now = DateTimeOffset.UtcNow;

        lock (_sync)
        {
            if (_hasBaseline)
            {
                double dt = (now - _prevUtc).TotalSeconds;
                if (dt > 0.15)
                {
                    downKBps = Math.Max(0, (rxTotal - _prevRx) / 1024.0 / dt);
                    upKBps = Math.Max(0, (txTotal - _prevTx) / 1024.0 / dt);
                }
            }
            _prevRx = rxTotal;
            _prevTx = txTotal;
            _prevUtc = now;
            _hasBaseline = true;

            if (_downloadHistoryKBps.Count >= 24) _downloadHistoryKBps.Dequeue();
            _downloadHistoryKBps.Enqueue(downKBps);
        }

        string? ssid = null;
        int? signal = null;
        if (active.OperationalStatus == OperationalStatus.Up && active.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            (ssid, signal) = ProbeWifiCached();

        bool isUp = active.OperationalStatus == OperationalStatus.Up;
        string quality = !isUp
            ? "Offline"
            : (signal.HasValue
                ? (signal >= 70 ? "Strong" : (signal >= 40 ? "Fair" : "Weak"))
                : "Connected");

        return new NetworkAdapterSummary(
            AdapterName: active.Name,
            InterfaceType: active.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : active.NetworkInterfaceType.ToString(),
            IsUp: isUp,
            LinkSpeedMbps: active.Speed > 0 ? active.Speed / 1_000_000 : 0,
            DownloadKBps: downKBps,
            UploadKBps: upKBps,
            WifiSsid: ssid,
            WifiSignalPercent: signal,
            ConnectionQuality: quality);
    }

    public async Task<NetworkLatencyResult> RunLatencyCheckAsync(string host = "1.1.1.1", CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 2500).WaitAsync(ct).ConfigureAwait(false);
            var res = reply.Status == IPStatus.Success
                ? new NetworkLatencyResult(true, host, reply.RoundtripTime, $"{reply.RoundtripTime} ms ({host})", now)
                : new NetworkLatencyResult(false, host, null, $"Ping {reply.Status}", now);
            lock (_sync) _lastLatency = res;
            return res;
        }
        catch (Exception ex)
        {
            var err = new NetworkLatencyResult(false, host, null, $"Unavailable ({ex.GetType().Name})", now);
            lock (_sync) _lastLatency = err;
            return err;
        }
    }

    private (string? Ssid, int? Signal) ProbeWifiCached()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            if ((now - _lastWifiProbeUtc) < TimeSpan.FromSeconds(10))
                return _cachedWifi;
        }

        string? ssid = null;
        int? signal = null;
        try
        {
            var psi = new ProcessStartInfo("netsh", "wlan show interfaces")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            using var p = Process.Start(psi);
            var output = p?.StandardOutput.ReadToEndAsync();
            if (p is not null && p.WaitForExit(800) && output is not null)
            {
                var text = output.GetAwaiter().GetResult();
                var mSsid = Regex.Match(text, @"^\s*SSID\s*:\s*(.+)$", RegexOptions.Multiline);
                var mSig = Regex.Match(text, @"^[^:\r\n]+:\s*(\d{1,3})\s*%", RegexOptions.Multiline);
                if (mSsid.Success) ssid = mSsid.Groups[1].Value.Trim();
                if (mSig.Success && int.TryParse(mSig.Groups[1].Value, out int sigPct)) signal = sigPct;
            }
        }
        catch
        {
        }

        lock (_sync)
        {
            _lastWifiProbeUtc = now;
            _cachedWifi = (ssid, signal);
            return _cachedWifi;
        }
    }
}
