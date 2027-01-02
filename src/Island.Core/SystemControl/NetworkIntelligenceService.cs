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
    int? WifiSignalPercent);

/// <summary>
/// Speed and Wi-Fi signal of the network in use, read when asked.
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
            .OrderByDescending(n => Rank(LeadsOut(n), n.NetworkInterfaceType, n.Speed))
            .FirstOrDefault() ?? all.FirstOrDefault();

        if (active is null)
        {
            return new NetworkAdapterSummary("No network adapter", "Disconnected", false, 0, 0, 0, null, null);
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

        return new NetworkAdapterSummary(
            AdapterName: active.Name,
            InterfaceType: active.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : active.NetworkInterfaceType.ToString(),
            IsUp: isUp,
            LinkSpeedMbps: active.Speed > 0 ? active.Speed / 1_000_000 : 0,
            DownloadKBps: downKBps,
            UploadKBps: upKBps,
            WifiSsid: ssid,
            WifiSignalPercent: signal);
    }

    /// <summary>The adapter that leads out of the PC comes first; virtual ones are often faster on paper but lead nowhere.</summary>
    public static (bool, bool, long) Rank(bool leadsOut, NetworkInterfaceType type, long speed)
        => (leadsOut, type is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet, speed);

    private static bool LeadsOut(NetworkInterface adapter)
    {
        try
        {
            return adapter.GetIPProperties().GatewayAddresses
                .Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any));
        }
        catch (NetworkInformationException)
        {
            return false;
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
