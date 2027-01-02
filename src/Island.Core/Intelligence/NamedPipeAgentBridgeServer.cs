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
    /// <summary>Like the first, but the sender stays to hear the answer.</summary>
    public const string QuestionPipeName = "ISLAND_Intelligence_Question";
    private const int MaxPayloadBytes = 1024 * 1024;
    private static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(5); // the bridge sends at once and leaves

    private readonly CancellationTokenSource _cts = new();
    private readonly object _diagSync = new();
    private readonly Dictionary<string, (long Received, long Deserialized, DateTimeOffset LastUtc, string LastError)> _sourceStats =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _name;
    private Task? _listenTask;
    private bool _disposed;

    public long TotalReceived { get; private set; }
    public long TotalDeserialized { get; private set; }
    public long TotalDeserializeErrors { get; private set; }
    public string LastError { get; private set; } = string.Empty;

    public event EventHandler<RawAgentBridgeEnvelope>? EnvelopeReceived;

    /// <param name="testName">Added to the pipe names, so that a test never meets the real island.</param>
    public NamedPipeAgentBridgeServer(string testName = "") => _name = testName;

    public void Start()
    {
        if (_disposed || _listenTask is not null)
            return;

        _listenTask = Task.WhenAll(
            Task.Run(() => ListenLoopAsync(PipeName + _name, PipeDirection.In, HandleConnectedClientAsync, _cts.Token)),
            Task.Run(() => ListenLoopAsync(QuestionPipeName + _name, PipeDirection.InOut, HandleQuestionAsync, _cts.Token)));
        AppLogger.Info($"ISLAND Intelligence Named Pipe listener started ({PipeName}).");
    }

    public bool TryGetSourceStats(string sourceKey, out (long Received, long Deserialized, DateTimeOffset LastUtc, string LastError) stats)
    {
        lock (_diagSync)
            return _sourceStats.TryGetValue(sourceKey, out stats);
    }

    private async Task ListenLoopAsync(string name, PipeDirection direction, Func<NamedPipeServerStream, CancellationToken, Task> handle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    name,
                    direction,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                // Hand off ownership to background reader so WaitForConnectionAsync resumes immediately!
                var accepted = server;
                server = null;
                _ = Task.Run(() => handle(accepted, ct), ct);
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

                if (total > 0)
                    Receive(ms.ToArray(), mayAnswer: false);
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

    // One line with the event comes in, one letter goes back. Nothing goes back when ISLAND has no answer
    private async Task HandleQuestionAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using (server)
        {
            AgentQuestion? question = null;
            try
            {
                using var ms = new MemoryStream();
                var buffer = new byte[4096];
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(ReadLimit);
                    while (ms.Length == 0 || ms.GetBuffer()[ms.Length - 1] != (byte)'\n')
                    {
                        int read = await server.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                        if (read <= 0 || ms.Length + read > MaxPayloadBytes)
                            return;
                        ms.Write(buffer, 0, read);
                    }
                }

                question = Receive(ms.ToArray(), mayAnswer: true)?.Question;
                if (question is null)
                    return;

                using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var gone = server.ReadAsync(buffer, done.Token).AsTask(); // it says nothing more, so this ends when it leaves
                if (await Task.WhenAny(question.Answer, gone).ConfigureAwait(false) == question.Answer && await question.Answer.ConfigureAwait(false) is { } allow)
                {
                    await server.WriteAsync(new[] { (byte)(allow ? 'a' : 'd') }, ct).ConfigureAwait(false);
                    await Task.WhenAny(gone, Task.Delay(ReadLimit, ct)).ConfigureAwait(false); // closing sooner could lose the answer
                }
                done.Cancel();
                try { await gone.ConfigureAwait(false); } catch { }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                AppLogger.Warn($"Bridge question failure: {ex.Message}");
            }
            finally
            {
                question?.Withdraw();
            }
        }
    }

    private RawAgentBridgeEnvelope? Receive(byte[] bytes, bool mayAnswer)
    {
        TotalReceived++;
        string json = Encoding.UTF8.GetString(bytes);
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
            return null;
        }

        if (envelope is null || string.IsNullOrWhiteSpace(envelope.Source))
        {
            TotalDeserializeErrors++;
            LastError = "Bridge envelope missing Source field.";
            AppLogger.Warn(LastError);
            return null;
        }

        TotalDeserialized++;
        var now = DateTimeOffset.UtcNow;
        lock (_diagSync)
        {
            _sourceStats.TryGetValue(envelope.Source, out var cur);
            _sourceStats[envelope.Source] = (cur.Received + 1, cur.Deserialized + 1, now, string.Empty);
        }

        AppLogger.Info($"Bridge event received: src={envelope.Source}, hook={envelope.HookEvent}, ping={envelope.IsDiagnosticPing}");
        envelope = envelope with { ReceivedUtc = now, Question = mayAnswer ? AgentQuestion.From(envelope) : null };
        EnvelopeReceived?.Invoke(this, envelope);
        return envelope;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
    }
}
