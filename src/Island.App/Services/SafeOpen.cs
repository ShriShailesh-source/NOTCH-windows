using System.Diagnostics;
using System.IO;

namespace Island.App.Services;

/// <summary>Opens files and folders whose paths may have come from another program, so a path can never become a command.</summary>
internal static class SafeOpen
{
    /// <summary>Opens a folder or file. Unless it <paramref name="mayRun"/>, only documents and pictures open;
    /// anything else is shown in its folder, because opening a script or program would run it.</summary>
    public static void Path(string path, bool mayRun)
    {
        if (Command(path, mayRun) is { } start)
            Process.Start(start);
    }

    public static void Terminal(string folder)
    {
        if (TerminalCommand(folder) is { } start)
            Process.Start(start);
    }

    internal static ProcessStartInfo? Command(string path, bool mayRun)
    {
        if (Clean(path) is not { } full)
            return null;
        if (Directory.Exists(full))
            return new ProcessStartInfo("explorer.exe", $"\"{full}\"") { UseShellExecute = true };
        if (!File.Exists(full))
            return null;
        return mayRun || IsDocument(full)
            ? new ProcessStartInfo(full) { UseShellExecute = true }
            : new ProcessStartInfo("explorer.exe", $"/select,\"{full}\"") { UseShellExecute = true };
    }

    // The folder is handed over as the place to start in, never as part of a command line
    internal static ProcessStartInfo? TerminalCommand(string folder)
        => Clean(folder) is { } full && Directory.Exists(full)
            ? new ProcessStartInfo("cmd.exe") { WorkingDirectory = full, UseShellExecute = true }
            : null;

    // Windows drops "x\.." before looking, so C:\x" & calc & "\.. counts as an existing folder. A real path has no quotes
    private static string? Clean(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('"') || !System.IO.Path.IsPathRooted(path))
            return null;
        try { return System.IO.Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static bool IsDocument(string path)
        => System.IO.Path.GetExtension(path).ToLowerInvariant() is
            ".txt" or ".md" or ".json" or ".xml" or ".yml" or ".yaml" or ".toml" or ".csv" or ".log" or
            ".cs" or ".xaml" or ".csproj" or ".c" or ".h" or ".cpp" or ".java" or ".rs" or ".go" or ".ts" or ".tsx" or ".css" or
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".pdf";
}
