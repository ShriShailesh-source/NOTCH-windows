using System.Net;
using System.Text;
using System.Text.Json;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.Core.Intelligence;

/// <summary>
/// Optional local-only HTTP loopback bridge (http://127.0.0.1:47629/) allowing the minimal
/// ISLAND ChatGPT Browser Observer MV3 extension to report UI generation states
/// (Idle, Composing, Sending, Generating, Completed, Error, Disconnected) without scraping memory
/// or reading prompt contents.
/// </summary>
public sealed class ChatGptLoopbackBridgeServer : IDisposable
{
    private readonly AgentEventRouter _router;
    private readonly Func<AppSettings> _settingsProvider;
    private readonly Action<string>? _onDownloadJson;
    private readonly object _sync = new();
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _listenTask;
    private int _port = 47629;
    private bool _disposed;

    public bool IsListening { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    public DateTimeOffset? LastActivityUtc { get; private set; }
    public string LastStateText { get; private set; } = "Disconnected";
    public long TotalBrowserEvents { get; private set; }
    public long TotalDownloadBridgeEvents { get; private set; }

    public ChatGptLoopbackBridgeServer(
        AgentEventRouter router,
        Func<AppSettings> settingsProvider,
        Action<string>? onDownloadJson = null)
    {
        _router = router;
        _settingsProvider = settingsProvider;
        _onDownloadJson = onDownloadJson;
    }

    public void StartOrRestart(int port, bool enabled)
    {
        if (_disposed) return;
        // Called on every settings change; leave a running listener alone.
        if (enabled && IsListening && _port == Math.Clamp(port, 1024, 65535)) return;
        Stop();
        if (!enabled) return;

        _port = Math.Clamp(port, 1024, 65535);
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            listener.Start();

            var cts = new CancellationTokenSource();
            lock (_sync)
            {
                _listener = listener;
                _cts = cts;
                IsListening = true;
                LastError = string.Empty;
            }
            _listenTask = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
            AppLogger.Info($"ChatGPT Browser Bridge listening on http://127.0.0.1:{_port}/");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            IsListening = false;
            AppLogger.Warn($"ChatGPT Browser Bridge failed to bind port {_port}: {ex.Message}");
        }
    }

    public void Stop()
    {
        HttpListener? l;
        CancellationTokenSource? c;
        lock (_sync)
        {
            l = _listener;
            c = _cts;
            _listener = null;
            _cts = null;
            IsListening = false;
        }
        try { c?.Cancel(); } catch { }
        try { l?.Stop(); l?.Close(); } catch { }
        try { c?.Dispose(); } catch { }
    }

    public void InjectJsonPayload(string payloadJson, bool isSimulated = false)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(payloadJson) ? "{}" : payloadJson);
        var root = doc.RootElement;
        string state = AgentJsonHelper.GetString(root, "state", "hook_event_name", "event");
        if (string.IsNullOrWhiteSpace(state)) state = "idle";

        var envelope = new RawAgentBridgeEnvelope
        {
            Source = "chatgpt-browser",
            HookEvent = state,
            PayloadJson = payloadJson,
            ReceivedUtc = DateTimeOffset.UtcNow,
            IsSimulated = isSimulated
        };

        var ev = _router.Ingest(envelope, _settingsProvider());
        if (ev is not null)
        {
            TotalBrowserEvents++;
            LastActivityUtc = DateTimeOffset.UtcNow;
            LastStateText = ev.State.ToString();
        }
    }

    public async Task<(bool Success, string Message)> TestSelfLoopbackAsync(CancellationToken ct = default)
    {
        if (!_settingsProvider().ChatGptBrowserBridgeEnabled)
            return (false, "ChatGPT Browser Bridge is disabled in Settings.");

        if (!IsListening)
            return (false, "Browser bridge is currently disabled or disconnected.");

        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var resp = await http.GetAsync($"http://127.0.0.1:{_port}/api/v1/health", ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
                return (true, $"Local bridge responsive on 127.0.0.1:{_port}");
            return (false, $"HTTP {(int)resp.StatusCode} from loopback bridge.");
        }
        catch (Exception ex)
        {
            return (false, $"Loopback health probe failed: {ex.Message}");
        }
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleRequestAsync(ctx), ct);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            var origin = ctx.Request.Headers["Origin"] ?? string.Empty;
            if (!IsTrustedOriginOrLoopbackClient(origin, ctx.Request.RemoteEndPoint?.Address))
            {
                ctx.Response.StatusCode = 403;
                ctx.Response.Close();
                return;
            }

            ApplySafeCors(ctx.Request, ctx.Response);
            if (ctx.Request.HttpMethod == "OPTIONS")
            {
                ctx.Response.StatusCode = 204;
                ctx.Response.Close();
                return;
            }

            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            if (path.Equals("/api/v1/health", StringComparison.OrdinalIgnoreCase))
            {
                bool chatGptEnabled = _settingsProvider().ChatGptBrowserBridgeEnabled;
                var body = Encoding.UTF8.GetBytes(
                    $$$"""{"ok":true,"app":"ISLAND","bridge":"local-companion","chatgptBridge":{{{(chatGptEnabled ? "true" : "false")}}},"downloadsBridge":true}""");
                ctx.Response.ContentType = "application/json";
                ctx.Response.StatusCode = 200;
                await ctx.Response.OutputStream.WriteAsync(body).ConfigureAwait(false);
                ctx.Response.Close();
                return;
            }

            if (path.Equals("/api/v1/downloads", StringComparison.OrdinalIgnoreCase) && ctx.Request.HttpMethod == "POST")
            {
                var contentType = ctx.Request.ContentType ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(contentType) &&
                    !contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase) &&
                    !contentType.Contains("text/plain", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Response.StatusCode = 415;
                    ctx.Response.Close();
                    return;
                }

                if (!IsTrustedDownloadBridgeOrigin(origin, ctx.Request.RemoteEndPoint?.Address))
                {
                    ctx.Response.StatusCode = 403;
                    ctx.Response.Close();
                    return;
                }

                string? dlJson = await ReadBodyBoundedAsync(ctx.Request, 64 * 1024).ConfigureAwait(false);
                if (dlJson is null)
                {
                    ctx.Response.StatusCode = 413;
                    ctx.Response.Close();
                    return;
                }

                InjectDownloadsJsonPayload(dlJson);

                var dlOk = Encoding.UTF8.GetBytes("""{"accepted":true}""");
                ctx.Response.ContentType = "application/json";
                ctx.Response.StatusCode = 200;
                await ctx.Response.OutputStream.WriteAsync(dlOk).ConfigureAwait(false);
                ctx.Response.Close();
                return;
            }

            if (path.Equals("/api/v1/chatgpt", StringComparison.OrdinalIgnoreCase) && ctx.Request.HttpMethod == "POST")
            {
                if (!_settingsProvider().ChatGptBrowserBridgeEnabled)
                {
                    ctx.Response.ContentType = "application/json";
                    ctx.Response.StatusCode = 403;
                    var disabled = Encoding.UTF8.GetBytes("""{"accepted":false,"reason":"ChatGPT browser bridge disabled in Settings"}""");
                    await ctx.Response.OutputStream.WriteAsync(disabled).ConfigureAwait(false);
                    ctx.Response.Close();
                    return;
                }

                var contentType = ctx.Request.ContentType ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(contentType) &&
                    !contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase) &&
                    !contentType.Contains("text/plain", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Response.StatusCode = 415;
                    ctx.Response.Close();
                    return;
                }

                string? json = await ReadBodyBoundedAsync(ctx.Request, 16 * 1024).ConfigureAwait(false);
                if (json is null)
                {
                    ctx.Response.StatusCode = 413;
                    ctx.Response.Close();
                    return;
                }

                using (var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json))
                {
                    var host = AgentJsonHelper.GetString(doc.RootElement, "sourceHost");
                    if (!string.IsNullOrWhiteSpace(host) &&
                        !host.Equals("chatgpt.com", StringComparison.OrdinalIgnoreCase) &&
                        !host.Equals("chat.openai.com", StringComparison.OrdinalIgnoreCase) &&
                        !host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
                    {
                        ctx.Response.StatusCode = 403;
                        ctx.Response.Close();
                        return;
                    }
                }

                InjectJsonPayload(json, isSimulated: false);
                var ok = Encoding.UTF8.GetBytes("""{"accepted":true}""");
                ctx.Response.ContentType = "application/json";
                ctx.Response.StatusCode = 200;
                await ctx.Response.OutputStream.WriteAsync(ok).ConfigureAwait(false);
                ctx.Response.Close();
                return;
            }

            ctx.Response.StatusCode = 404;
            ctx.Response.Close();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
        }
    }

    /// <summary>Reads the request body, or returns null as soon as it exceeds <paramref name="maxBytes"/>.</summary>
    private static async Task<string?> ReadBodyBoundedAsync(HttpListenerRequest request, int maxBytes)
    {
        if (request.ContentLength64 > maxBytes)
            return null;

        using var body = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await request.InputStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (body.Length + read > maxBytes)
                return null;
            body.Write(buffer, 0, read);
        }

        body.Position = 0;
        using var reader = new StreamReader(body, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public void InjectDownloadsJsonPayload(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
            return;

        TotalDownloadBridgeEvents++;
        LastActivityUtc = DateTimeOffset.UtcNow;
        _onDownloadJson?.Invoke(payloadJson);
    }

    public static bool IsTrustedDownloadBridgeOrigin(string? origin, IPAddress? remoteAddress)
    {
        if (remoteAddress is not null && !IPAddress.IsLoopback(remoteAddress))
            return false;

        if (string.IsNullOrWhiteSpace(origin))
            return true;

        return origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
               origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase) ||
               origin.StartsWith("extension://", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTrustedOriginOrLoopbackClient(string? origin, IPAddress? remoteAddress)
    {
        if (remoteAddress is not null && !IPAddress.IsLoopback(remoteAddress))
            return false;

        if (string.IsNullOrWhiteSpace(origin))
            return true;

        return origin.Equals("https://chatgpt.com", StringComparison.OrdinalIgnoreCase) ||
               origin.Equals("https://chat.openai.com", StringComparison.OrdinalIgnoreCase) ||
               origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
               origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase) ||
               origin.StartsWith("extension://", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplySafeCors(HttpListenerRequest req, HttpListenerResponse res)
    {
        var origin = req.Headers["Origin"] ?? string.Empty;
        if (IsTrustedOriginOrLoopbackClient(origin, req.RemoteEndPoint?.Address) && !string.IsNullOrWhiteSpace(origin))
        {
            res.Headers["Access-Control-Allow-Origin"] = origin;
            res.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
            res.Headers["Access-Control-Allow-Headers"] = "Content-Type";
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
