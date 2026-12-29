using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Island.Core.Services;

namespace Island.Core.Intelligence;

/// <summary>
/// Concurrent local Named Pipe server receiving hook payloads from ISLAND-Bridge.exe.
/// Immediately hands off each connected stream to a background reader task before accepting the
/// next client so burst events never encounter pipe-not-found timing windows.
/// </summary>
public sealed class NamedPipeAgentBridgeServer : IDisposable
{
    public const string PipeName = "ISLAND_Intelligence_Bridge";
    private const int MaxPayloadBytes = 1024 * 1024;
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5); // the bridge sends at once and leaves

    private readonly CancellationTokenSource _cts = new();
    private readonly object _diagSync = new();
    private readonly Dictionary<string, (long Received, long Deserialized, DateTimeOffset LastUtc, string LastError)> _sourceStats =
        new(StringComparer.OrdinalIgnoreCase);

    private Task? _listenTask;
    private bool _disposed;

    public long TotalReceived { get; private set; }
    public long TotalDeserialized { get; private set; }
    public long TotalDeserializeErrors { get; private set; }
    public string LastError { get; private set; } = string.Empty;

    public event EventHandler<RawAgentBridgeEnvelope>? EnvelopeReceived;

    public void Start()
    {
        if (_disposed || _listenTask is not null)
            return;

        _listenTask = Task.Run(() => ListenLoopAsync(_cts.Token));
        AppLogger.Info($"ISLAND Intelligence Named Pipe listener started ({PipeName}).");
    }

    public bool TryGetSourceStats(string sourceKey, out (long Received, long Deserialized, DateTimeOffset LastUtc, string LastError) stats)
    {
        lock (_diagSync)
            return _sourceStats.TryGetValue(sourceKey, out stats);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                // Hand off ownership to background reader so WaitForConnectionAsync resumes immediately!
                var accepted = server;
                server = null;
                _ = Task.Run(() => HandleConnectedClientAsync(accepted, ct), ct);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                server?.Dispose();
                LastError = ex.Message;
                AppLogger.Warn($"Agent pipe listener handled transient error: {ex.Message}");
                try { await Task.Delay(120, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task HandleConnectedClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using (server)
        {
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(ReadLimit);
                using var ms = new MemoryStream();
                var buffer = new byte[4096];
                int total = 0;
                while (total < MaxPayloadBytes)
                {
                    int read = await server.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, MaxPayloadBytes - total)), limit.Token).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buffer, 0, read);
                    total += read;
                }

                if (total <= 0)
                    return;

                TotalReceived++;
                string json = Encoding.UTF8.GetString(ms.ToArray());
                RawAgentBridgeEnvelope? envelope = null;
                try
                {
                    envelope = JsonSerializer.Deserialize<RawAgentBridgeEnvelope>(json);
                }
                catch (Exception jsonEx)
                {
                    TotalDeserializeErrors++;
                    LastError = $"JSON parse error: {jsonEx.Message}";
                    AppLogger.Warn($"Bridge JSON deserialize error: {jsonEx.Message}");
                    return;
                }

                if (envelope is null || string.IsNullOrWhiteSpace(envelope.Source))
                {
                    TotalDeserializeErrors++;
                    LastError = "Bridge envelope missing Source field.";
                    AppLogger.Warn(LastError);
                    return;
                }

                TotalDeserialized++;
                var now = DateTimeOffset.UtcNow;
                lock (_diagSync)
                {
                    _sourceStats.TryGetValue(envelope.Source, out var cur);
                    _sourceStats[envelope.Source] = (cur.Received + 1, cur.Deserialized + 1, now, string.Empty);
                }

                AppLogger.Info($"Bridge event received: src={envelope.Source}, hook={envelope.HookEvent}, ping={envelope.IsDiagnosticPing}");
                EnvelopeReceived?.Invoke(this, envelope with { ReceivedUtc = now });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                AppLogger.Warn($"Bridge client read failure: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}
