using System.Net.Http;
using System.Net.NetworkInformation;

namespace Island.Core.SystemControl;

public enum InternetQuality { Good, Slow, NoInternet }

/// <param name="Detail">One plain sentence on how the answer was reached.</param>
public sealed record InternetCheckResult(InternetQuality Quality, string Detail, DateTimeOffset MeasuredUtc)
{
    public string Badge => Quality switch
    {
        InternetQuality.Good => "Good",
        InternetQuality.Slow => "Slow",
        _ => "No internet"
    };
}

/// <summary>
/// Says whether the internet really works, which a strong Wi-Fi signal does not. A small HTTPS request decides,
/// because some networks block ping; ping only adds the response time. Runs when asked, never by itself.
/// </summary>
public sealed class InternetCheckService
{
    public static readonly TimeSpan SlowPing = TimeSpan.FromMilliseconds(300);
    public static readonly TimeSpan SlowWebsite = TimeSpan.FromSeconds(2); // name lookup, secure connection and answer together

    // Both exist for this purpose and answer with an empty page
    private static readonly Uri[] Websites =
    {
        new("https://cp.cloudflare.com/generate_204"),
        new("https://www.gstatic.com/generate_204")
    };

    private readonly HttpMessageInvoker _http;
    private readonly Func<CancellationToken, Task<TimeSpan?>> _ping;
    private readonly TimeSpan _secondTryAfter;
    private readonly TimeSpan _giveUpAfter;

    public InternetCheckService(
        HttpMessageHandler? handler = null,
        Func<CancellationToken, Task<TimeSpan?>>? ping = null,
        TimeSpan? secondTryAfter = null,
        TimeSpan? giveUpAfter = null)
    {
        // A new connection each time: a kept one could hide a network that has since changed
        _http = new HttpMessageInvoker(handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.Zero
        });
        _ping = ping ?? PingAsync;
        _secondTryAfter = secondTryAfter ?? TimeSpan.FromSeconds(2.5);
        _giveUpAfter = giveUpAfter ?? TimeSpan.FromSeconds(8);
    }

    public async Task<InternetCheckResult> CheckAsync(CancellationToken ct = default)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(_giveUpAfter);

        var pinging = QuietAsync(_ping, stop.Token);
        var website = await OpenAnyWebsiteAsync(stop.Token).ConfigureAwait(false);
        var ping = await pinging.ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return Judge(ping, website, DateTimeOffset.UtcNow);
    }

    public static InternetCheckResult Judge(TimeSpan? ping, TimeSpan? website, DateTimeOffset now)
    {
        if (website is not { } web)
            return new(InternetQuality.NoInternet, ping is null ? "No reply from the internet" : "Websites don't open on this network", now);
        if (ping >= SlowPing)
            return new(InternetQuality.Slow, $"Replies take {ping.Value.TotalMilliseconds:F0} ms", now);
        if (web >= SlowWebsite)
            return new(InternetQuality.Slow, $"Websites take {web.TotalSeconds:F1} s to answer", now);
        return new(InternetQuality.Good, $"Replies take {(ping ?? web).TotalMilliseconds:F0} ms", now);
    }

    // The second website is asked when the first fails or is slow to answer; the first answer wins
    private async Task<TimeSpan?> OpenAnyWebsiteAsync(CancellationToken ct)
    {
        using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var first = QuietAsync(t => OpenAsync(Websites[0], t), done.Token);
        await Task.WhenAny(first, Task.Delay(_secondTryAfter, done.Token)).ConfigureAwait(false);
        if (first.IsCompleted && await first.ConfigureAwait(false) is { } quick)
        {
            done.Cancel();
            return quick;
        }

        var second = QuietAsync(t => OpenAsync(Websites[1], t), done.Token);
        var winner = await Task.WhenAny(first, second).ConfigureAwait(false);
        var took = await winner.ConfigureAwait(false) ?? await (winner == first ? second : first).ConfigureAwait(false);
        done.Cancel();
        return took;
    }

    // Any answer counts. A hotspot's sign-in page cannot pretend to be these sites over HTTPS
    private async Task<TimeSpan?> OpenAsync(Uri website, CancellationToken ct)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        using var request = new HttpRequestMessage(HttpMethod.Get, website);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        return System.Diagnostics.Stopwatch.GetElapsedTime(start);
    }

    // The faster of two, as Wi-Fi that was resting makes the first one late
    private static async Task<TimeSpan?> PingAsync(CancellationToken ct)
    {
        TimeSpan? best = null;
        for (int i = 0; i < 2; i++)
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync("1.1.1.1", 1000).WaitAsync(ct).ConfigureAwait(false);
            if (reply.Status != IPStatus.Success) break;
            var took = TimeSpan.FromMilliseconds(reply.RoundtripTime);
            if (best is null || took < best) best = took;
        }
        return best;
    }

    private static async Task<TimeSpan?> QuietAsync(Func<CancellationToken, Task<TimeSpan?>> ask, CancellationToken ct)
    {
        try { return await ask(ct).WaitAsync(ct).ConfigureAwait(false); }
        catch { return null; } // no answer, whatever the reason
    }
}
