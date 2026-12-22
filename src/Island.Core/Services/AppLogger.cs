using System.Text;

namespace Island.Core.Services;

public static class AppLogger
{
    private static readonly object Sync = new();
    private static string? _logFilePath;
    private const long MaxLogBytes = 1024 * 1024; // 1 MB rotation cap

    public static string LogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ISLAND",
        "logs");

    public static string LogFilePath => _logFilePath ??= Path.Combine(LogDirectory, "island.log");

    public static void Initialize(string? customLogPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customLogPath))
            _logFilePath = customLogPath;

        try
        {
            var dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }
        catch
        {
            // Logging must never crash the host process
        }
    }

    public static void Info(string message) => Write("INFO", message, null);
    public static void Warn(string message) => Write("WARN", message, null);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", message, ex);

    private static void Write(string level, string message, Exception? ex)
    {
        try
        {
            lock (Sync)
            {
                var path = LogFilePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    var backup = path + ".prev";
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(path, backup);
                }

                var sb = new StringBuilder();
                sb.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                  .Append(" [").Append(level).Append("] ")
                  .AppendLine(message);
                if (ex is not null)
                    sb.AppendLine(ex.ToString());

                File.AppendAllText(path, sb.ToString());
            }
        }
        catch
        {
            // Never throw from logger
        }
    }
}
