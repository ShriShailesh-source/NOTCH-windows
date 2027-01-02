using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Island.Bridge;

internal static class Program
{
    private const string PipeName = "ISLAND_Intelligence_Bridge";
    private const int MaxBytes = 1024 * 1024;
    private const int StdinDeadlineMs = 750;
    private static readonly int[] RetryConnectTimeoutsMs = { 150, 220, 300 };

    public static int Main(string[] args)
    {
        bool emitEmptyJson = false;
        bool isDiagnosticPing = false;
        string source = "custom";
        string hookEvent = string.Empty;
        string payloadJson = string.Empty;
        string? diagError = null;
        string pipeOutcome = "Skipped";

        if (args is ["--console-title", var pid])
        {
            using var answer = Console.OpenStandardOutput(); // opened first, as joining another terminal replaces it
            if (uint.TryParse(pid, out uint id))
                answer.Write(Encoding.UTF8.GetBytes(ConsoleProcesses.TitleOf(id)));
            return 0;
        }

        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] is "--source" or "-s" && i + 1 < args.Length)
                {
                    source = args[++i];
                }
                else if (args[i] is "--event" or "-e" or "--hook" or "-k" && i + 1 < args.Length)
                {
                    hookEvent = args[++i];
                }
                else if (args[i] is "--payload" or "-p" && i + 1 < args.Length)
                {
                    payloadJson = args[++i];
                }
                else if (args[i] is "--emit-empty-json")
                {
                    emitEmptyJson = true;
                }
                else if (args[i] is "--ping")
                {
                    isDiagnosticPing = true;
                    if (string.IsNullOrWhiteSpace(hookEvent))
                        hookEvent = "__diagnostic_ping";
                }
                else if (string.IsNullOrWhiteSpace(payloadJson) && args[i].TrimStart().StartsWith('{'))
                {
                    payloadJson = args[i];
                }
            }

            if (string.Equals(source, "antigravity", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(source, "agy", StringComparison.OrdinalIgnoreCase))
            {
                emitEmptyJson = true;
            }

            // With ISLAND closed there is nothing to wait for, so don't slow the agent down.
            if (!isDiagnosticPing && !Mutex.TryOpenExisting(@"Local\ISLAND_DynamicIsland_SingleInstance", out _))
                return Finish(emitEmptyJson);

            if (!isDiagnosticPing && string.IsNullOrWhiteSpace(payloadJson) && Console.IsInputRedirected)
            {
                payloadJson = ReadStdinBounded(MaxBytes, StdinDeadlineMs);
            }

            if (string.IsNullOrWhiteSpace(payloadJson))
                payloadJson = "{}";

            var envelope = new
            {
                Source = source,
                HookEvent = hookEvent,
                PayloadJson = payloadJson,
                HostProcesses = ConsoleProcesses.Ancestors(),
                IsSimulated = false,
                IsDiagnosticPing = isDiagnosticPing || string.Equals(hookEvent, "__diagnostic_ping", StringComparison.OrdinalIgnoreCase)
            };

            byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope));
            if (bytes.Length > MaxBytes)
            {
                pipeOutcome = $"PayloadTooLarge({bytes.Length})";
                WriteBridgeTrace(source, hookEvent, payloadJson.Length, pipeOutcome, "Payload exceeded 64KB cap");
                return Finish(emitEmptyJson);
            }

            // Only Claude in a terminal asks there as well while this waits. Anywhere else it would hold the agent up
            if (source == "claude" && hookEvent == "PermissionRequest" && Environment.GetEnvironmentVariable("CLAUDE_CODE_ENTRYPOINT") == "cli"
                && Question.Ask(bytes, envelope.HostProcesses, out string? answer))
            {
                WriteBridgeTrace(source, hookEvent, payloadJson.Length, answer is null ? "AskedNoAnswer" : "Asked:" + answer, null);
                if (answer is not null)
                    Console.Out.Write(answer == "allow"
                        ? """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"allow"}}}"""
                        : """{"hookSpecificOutput":{"hookEventName":"PermissionRequest","decision":{"behavior":"deny","message":"The user said no."}}}""");
                return 0;
            }

            bool delivered = false;
            Exception? lastConnectEx = null;
            foreach (int timeout in RetryConnectTimeoutsMs)
            {
                try
                {
                    using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                    pipe.Connect(isDiagnosticPing ? 600 : timeout);
                    pipe.Write(bytes, 0, bytes.Length);
                    pipe.Flush();
                    delivered = true;
                    pipeOutcome = "Delivered";
                    break;
                }
                catch (Exception ex)
                {
                    lastConnectEx = ex;
                    Thread.Sleep(25);
                }
            }

            if (!delivered)
            {
                pipeOutcome = "ConnectFailed";
                diagError = lastConnectEx?.Message ?? "Named pipe unreachable";
                WriteBridgeTrace(source, hookEvent, payloadJson.Length, pipeOutcome, diagError);
                return Finish(emitEmptyJson, isDiagnosticPing ? 1 : 0);
            }

            WriteBridgeTrace(source, hookEvent, payloadJson.Length, pipeOutcome, null);
        }
        catch (Exception ex)
        {
            diagError = ex.Message;
            WriteBridgeTrace(source, hookEvent, payloadJson.Length, "Exception", diagError);
            return Finish(emitEmptyJson, isDiagnosticPing ? 1 : 0);
        }

        return Finish(emitEmptyJson);
    }

    private static string ReadStdinBounded(int maxBytes, int timeoutMs)
    {
        try
        {
            using var ms = new MemoryStream();
            var stdin = Console.OpenStandardInput();
            using var cts = new CancellationTokenSource(timeoutMs);

            var readTask = Task.Run(async () =>
            {
                var buf = new byte[4096];
                while (ms.Length < maxBytes)
                {
                    int read = await stdin.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, maxBytes - ms.Length)), cts.Token).ConfigureAwait(false);
                    if (read <= 0) break;
                    ms.Write(buf, 0, read);
                }
            }, cts.Token);

            try { readTask.Wait(timeoutMs); } catch { }
            return ms.Length > 0 ? Encoding.UTF8.GetString(ms.ToArray()) : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void WriteBridgeTrace(string source, string hookEvent, int payloadChars, string outcome, string? error)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ISLAND",
                "logs");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "bridge.log");
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 262144)
                File.Move(logPath, Path.Combine(dir, "bridge.prev.log"), overwrite: true);

            string errPart = string.IsNullOrWhiteSpace(error) ? string.Empty : $" err=\"{error.Replace('"', '\'')}\"";
            string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} src={source} evt={hookEvent} bytes={payloadChars} status={outcome}{errPart}{Environment.NewLine}";
            File.AppendAllText(logPath, line);
        }
        catch
        {
            // Logging must never block or fail bridge exit
        }
    }

    private static int Finish(bool emitEmptyJson, int exitCode = 0)
    {
        if (emitEmptyJson)
        {
            try
            {
                Console.Out.Write("{}");
                Console.Out.Flush();
            }
            catch { }
        }
        return exitCode;
    }
}
