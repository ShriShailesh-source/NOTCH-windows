using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text.RegularExpressions;
using Island.Core.Services;

namespace Island.Core.Intelligence;

/// <summary>
/// Independent Windows process and workspace presence detector for AI coding tools.
/// Distinguishes running applications (process presence) from confirmed hook task activity,
/// supports multiple simultaneous instances per provider, and never invents task text or scrapes private memory.
/// </summary>
public sealed class AgentPresenceService
{
    public sealed record RawProcessInfo(
        int ProcessId,
        int? ParentProcessId,
        string ProcessName,
        string ExecutablePath,
        string CommandLine,
        string MainWindowTitle,
        DateTimeOffset StartedUtc);

    private readonly Func<IReadOnlyList<RawProcessInfo>> _scanner;
    private readonly object _sync = new();
    private IReadOnlyList<AgentProcessPresence> _latest = Array.Empty<AgentProcessPresence>();

    public event EventHandler<IReadOnlyList<AgentProcessPresence>>? PresenceUpdated;

    public AgentPresenceService(Func<IReadOnlyList<RawProcessInfo>>? customScanner = null)
    {
        _scanner = customScanner ?? ScanLiveWindowsProcesses;
    }

    public IReadOnlyList<AgentProcessPresence> Latest
    {
        get { lock (_sync) return _latest; }
    }

    public IReadOnlyList<AgentProcessPresence> Refresh(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        IReadOnlyList<RawProcessInfo> raw;
        try
        {
            raw = _scanner();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"AgentPresenceService scan failed cleanly: {ex.Message}");
            raw = Array.Empty<RawProcessInfo>();
        }

        var classified = ClassifyProcesses(raw, now);
        lock (_sync)
        {
            _latest = classified;
        }
        PresenceUpdated?.Invoke(this, classified);
        return classified;
    }

    /// <summary>
    /// Pure classification logic grouping Chromium helpers while preserving distinct app/CLI instances.
    /// Public so unit tests can verify exact multi-instance and provider disambiguation behavior.
    /// </summary>
    public static IReadOnlyList<AgentProcessPresence> ClassifyProcesses(
        IReadOnlyList<RawProcessInfo> rawProcesses,
        DateTimeOffset nowUtc)
    {
        var results = new List<AgentProcessPresence>();
        if (rawProcesses.Count == 0)
            return results;

        var rawByPid = rawProcesses.ToDictionary(p => p.ProcessId);

        // 1. Google Antigravity main window instances (skip Electron renderers/gpu/crashpad/sidecars)
        var antigravityWindows = rawProcesses
            .Where(p => p.ProcessName.Equals("Antigravity", StringComparison.OrdinalIgnoreCase) &&
                        !IsElectronChildHelper(p.CommandLine))
            .OrderBy(p => p.StartedUtc)
            .ToList();

        var languageServers = rawProcesses
            .Where(p => p.ProcessName.Equals("language_server", StringComparison.OrdinalIgnoreCase) &&
                        p.CommandLine.Contains("antigravity", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var agy in antigravityWindows)
        {
            string project = DeriveProjectFromWindowTitle(agy.MainWindowTitle, "Antigravity");
            if (string.IsNullOrWhiteSpace(project))
                project = DeriveWorkspaceHint(agy.CommandLine);
            if (string.IsNullOrWhiteSpace(project))
                project = "Antigravity IDE";

            results.Add(new AgentProcessPresence(
                InstanceKey: $"Antigravity:pid-{agy.ProcessId}",
                Provider: AgentKind.Antigravity,
                ProviderDisplayName: "Antigravity",
                ProcessId: agy.ProcessId,
                ParentProcessId: agy.ParentProcessId,
                ProcessName: agy.ProcessName,
                ExecutablePath: agy.ExecutablePath,
                WorkspacePath: string.Empty,
                ProjectName: project,
                WindowTitle: agy.MainWindowTitle,
                StartedUtc: agy.StartedUtc,
                ObservedUtc: nowUtc));
        }

        // Fallback if language_server is alive cleanly even if UI window wasn't captured
        if (antigravityWindows.Count == 0 && languageServers.Count > 0)
        {
            foreach (var ls in languageServers)
            {
                results.Add(new AgentProcessPresence(
                    InstanceKey: $"Antigravity:pid-{ls.ProcessId}",
                    Provider: AgentKind.Antigravity,
                    ProviderDisplayName: "Antigravity",
                    ProcessId: ls.ProcessId,
                    ParentProcessId: ls.ParentProcessId,
                    ProcessName: ls.ProcessName,
                    ExecutablePath: ls.ExecutablePath,
                    WorkspacePath: string.Empty,
                    ProjectName: "Antigravity Engine",
                    WindowTitle: ls.MainWindowTitle,
                    StartedUtc: ls.StartedUtc,
                    ObservedUtc: nowUtc));
            }
        }

        // 2. OpenAI Codex CLI & App-Server instances (distinct PIDs)
        var codexProcs = rawProcesses
            .Where(p => p.ProcessName.Equals("codex", StringComparison.OrdinalIgnoreCase) &&
                        !IsChromiumHelper(p.CommandLine))
            .OrderBy(p => p.StartedUtc)
            .ToList();

        foreach (var cx in codexProcs)
        {
            string workspace = DeriveCodexWorkspaceFromArgs(cx.CommandLine);
            string project = !string.IsNullOrWhiteSpace(workspace)
                ? AgentJsonHelper.DeriveProjectName(workspace)
                : (cx.CommandLine.Contains("app-server", StringComparison.OrdinalIgnoreCase) ? "Codex Desktop" : "Codex CLI");

            results.Add(new AgentProcessPresence(
                InstanceKey: $"OpenAICodex:pid-{cx.ProcessId}",
                Provider: AgentKind.OpenAICodex,
                ProviderDisplayName: "OpenAI Codex",
                ProcessId: cx.ProcessId,
                ParentProcessId: cx.ParentProcessId,
                ProcessName: cx.ProcessName,
                ExecutablePath: cx.ExecutablePath,
                WorkspacePath: workspace,
                ProjectName: project,
                WindowTitle: cx.MainWindowTitle,
                StartedUtc: cx.StartedUtc,
                ObservedUtc: nowUtc));
        }

        // 3. Claude Code CLI processes
        var claudeProcs = rawProcesses
            .Where(p => p.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase) &&
                        !IsChromiumHelper(p.CommandLine))
            .OrderBy(p => p.StartedUtc)
            .ToList();

        foreach (var cl in claudeProcs)
        {
            // The Claude desktop app is also claude.exe; list it as an open app, not as a CLI session.
            bool isDesktopApp = IsClaudeDesktopApp(cl.ExecutablePath);
            string workspace = DeriveWorkspaceHint(cl.CommandLine);
            string project = !string.IsNullOrWhiteSpace(workspace)
                ? AgentJsonHelper.DeriveProjectName(workspace)
                : (!string.IsNullOrWhiteSpace(cl.MainWindowTitle) ? cl.MainWindowTitle : "Claude Code CLI");
            if (isDesktopApp)
                project = "Claude Desktop";

            results.Add(new AgentProcessPresence(
                InstanceKey: $"ClaudeCode:pid-{cl.ProcessId}",
                Provider: AgentKind.ClaudeCode,
                ProviderDisplayName: "Claude Code",
                ProcessId: cl.ProcessId,
                ParentProcessId: cl.ParentProcessId,
                ProcessName: cl.ProcessName,
                ExecutablePath: cl.ExecutablePath,
                WorkspacePath: workspace,
                ProjectName: project,
                WindowTitle: cl.MainWindowTitle,
                StartedUtc: cl.StartedUtc,
                ObservedUtc: nowUtc,
                IsDesktopHostOnly: isDesktopApp));
        }

        // 4. ChatGPT UI process: strictly isolate OpenAI.Codex Desktop wrapper (belongs to OpenAICodex!) from standalone ChatGPT app!
        var chatGptMainWindows = rawProcesses
            .Where(p => p.ProcessName.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) &&
                        !IsElectronChildHelper(p.CommandLine))
            .OrderBy(p => p.StartedUtc)
            .ToList();

        foreach (var cg in chatGptMainWindows)
        {
            bool isCodexDesktopHost = cg.ExecutablePath.Contains("OpenAI.Codex", StringComparison.OrdinalIgnoreCase) ||
                                      cg.CommandLine.Contains("OpenAI.Codex", StringComparison.OrdinalIgnoreCase);

            if (isCodexDesktopHost)
            {
                // OpenAI.Codex\ChatGPT.exe is the Electron host for Codex Desktop, NOT ChatGPT standalone.
                // If codex.exe from OpenAI.Codex is already tracked above, merge quietly into that host instead of creating duplicate/misattributed ChatGPT entries.
                bool codexChildAlreadyPresent = codexProcs.Any(c =>
                    c.ExecutablePath.Contains("OpenAI.Codex", StringComparison.OrdinalIgnoreCase) ||
                    c.CommandLine.Contains("app-server", StringComparison.OrdinalIgnoreCase));
                if (!codexChildAlreadyPresent)
                {
                    results.Add(new AgentProcessPresence(
                        InstanceKey: $"OpenAICodex:host-pid-{cg.ProcessId}",
                        Provider: AgentKind.OpenAICodex,
                        ProviderDisplayName: "OpenAI Codex",
                        ProcessId: cg.ProcessId,
                        ParentProcessId: cg.ParentProcessId,
                        ProcessName: cg.ProcessName,
                        ExecutablePath: cg.ExecutablePath,
                        WorkspacePath: string.Empty,
                        ProjectName: "Codex Desktop",
                        WindowTitle: cg.MainWindowTitle,
                        StartedUtc: cg.StartedUtc,
                        ObservedUtc: nowUtc,
                        IsDesktopHostOnly: true));
                }
            }
            else
            {
                results.Add(new AgentProcessPresence(
                    InstanceKey: $"ChatGPT:pid-{cg.ProcessId}",
                    Provider: AgentKind.ChatGPT,
                    ProviderDisplayName: "ChatGPT",
                    ProcessId: cg.ProcessId,
                    ParentProcessId: cg.ParentProcessId,
                    ProcessName: cg.ProcessName,
                    ExecutablePath: cg.ExecutablePath,
                    WorkspacePath: string.Empty,
                    ProjectName: string.IsNullOrWhiteSpace(cg.MainWindowTitle) ? "ChatGPT Desktop" : cg.MainWindowTitle,
                    WindowTitle: cg.MainWindowTitle,
                    StartedUtc: cg.StartedUtc,
                    ObservedUtc: nowUtc,
                    IsDesktopHostOnly: true));
            }
        }

        // 4b. Browser windows visibly open on ChatGPT (skip Codex web routes/titles to prevent cross-attribution)
        var chatGptBrowsers = rawProcesses
            .Where(p => p.ProcessName is "chrome" or "msedge" or "brave" or "firefox" &&
                        !string.IsNullOrWhiteSpace(p.MainWindowTitle) &&
                        p.MainWindowTitle.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase) &&
                        !p.MainWindowTitle.Contains("Codex", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.StartedUtc)
            .ToList();

        foreach (var br in chatGptBrowsers)
        {
            results.Add(new AgentProcessPresence(
                InstanceKey: $"ChatGPT:browser-pid-{br.ProcessId}",
                Provider: AgentKind.ChatGPT,
                ProviderDisplayName: "ChatGPT",
                ProcessId: br.ProcessId,
                ParentProcessId: br.ParentProcessId,
                ProcessName: br.ProcessName,
                ExecutablePath: br.ExecutablePath,
                WorkspacePath: string.Empty,
                ProjectName: "Browser Session",
                WindowTitle: br.MainWindowTitle,
                StartedUtc: br.StartedUtc,
                ObservedUtc: nowUtc,
                IsDesktopHostOnly: true));
        }

        return results;
    }

    private static bool IsChromiumHelper(string commandLine)
        => commandLine.Contains("--type=", StringComparison.OrdinalIgnoreCase);

    private static bool IsClaudeDesktopApp(string executablePath)
        => executablePath.Contains(@"\WindowsApps\Claude_", StringComparison.OrdinalIgnoreCase) ||
           executablePath.Contains(@"\AnthropicClaude\", StringComparison.OrdinalIgnoreCase);

    private static bool IsElectronChildHelper(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return false;

        return commandLine.Contains("--type=", StringComparison.OrdinalIgnoreCase)
            || commandLine.Contains("--import=", StringComparison.OrdinalIgnoreCase)
            || commandLine.Contains("mcp_entry", StringComparison.OrdinalIgnoreCase)
            || commandLine.Contains("dist/server", StringComparison.OrdinalIgnoreCase)
            || commandLine.Contains("launch.mjs", StringComparison.OrdinalIgnoreCase)
            || commandLine.Contains("main.mjs", StringComparison.OrdinalIgnoreCase);
    }

    private static string DeriveProjectFromWindowTitle(string? title, string appSuffix)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var clean = title.Trim();
        var sepIdx = clean.LastIndexOf(" - ", StringComparison.Ordinal);
        if (sepIdx > 0 && clean[(sepIdx + 3)..].Contains(appSuffix, StringComparison.OrdinalIgnoreCase))
            clean = clean[..sepIdx].Trim();

        return clean.Length > 48 ? clean[..47] + "…" : clean;
    }

    private static string DeriveWorkspaceHint(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return string.Empty;

        var m = Regex.Match(commandLine, @"(?:--cwd|--cd|--project|-C)\s+""?([A-Za-z]:\\[^""\s]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : string.Empty;
    }

    private static string DeriveCodexWorkspaceFromArgs(string commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return string.Empty;

        var fromFlag = DeriveWorkspaceHint(commandLine);
        if (!string.IsNullOrWhiteSpace(fromFlag))
            return fromFlag;

        // Avoid returning ~/.codex helper dir when identifying real project workspace
        var matches = Regex.Matches(commandLine, @"""?([A-Za-z]:\\[^""\r\n]+?)""?(?=\s+--|\s*$)");
        foreach (Match match in matches)
        {
            var val = match.Groups[1].Value.Trim();
            if (!val.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) &&
                !val.EndsWith(@"\.codex", StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(val))
            {
                return val;
            }
        }
        return string.Empty;
    }

    private static IReadOnlyList<RawProcessInfo> ScanLiveWindowsProcesses()
    {
        var candidates = new List<RawProcessInfo>();
        var targetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Antigravity", "language_server", "codex", "claude", "ChatGPT", "chrome", "msedge", "brave", "firefox"
        };

        var matchedPids = new List<Process>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (!targetNames.Contains(proc.ProcessName))
                {
                    proc.Dispose();
                    continue;
                }
                if (proc.ProcessName is "chrome" or "msedge" or "brave" or "firefox")
                {
                    // Skip background browser renderers with no visible ChatGPT window title (zero WMI overhead!)
                    if (string.IsNullOrWhiteSpace(proc.MainWindowTitle) ||
                        !proc.MainWindowTitle.Contains("ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                        proc.MainWindowTitle.Contains("Codex", StringComparison.OrdinalIgnoreCase))
                    {
                        proc.Dispose();
                        continue;
                    }
                }
                matchedPids.Add(proc);
            }
            catch
            {
                proc.Dispose();
            }
        }

        if (matchedPids.Count == 0)
            return candidates;

        // Query Win32_Process ONLY for matching names (fast WQL filter, avoids scanning 300+ OS processes!)
        var wmiMeta = new Dictionary<int, (int? ParentPid, string ExePath, string CmdLine)>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, ParentProcessId, ExecutablePath, CommandLine FROM Win32_Process " +
                "WHERE Name='Antigravity.exe' OR Name='language_server.exe' OR Name='codex.exe' OR Name='claude.exe' OR Name='ChatGPT.exe'");
            using var results = searcher.Get();
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    if (obj["ProcessId"] is uint pid)
                    {
                        int? ppid = obj["ParentProcessId"] is uint p ? (int)p : null;
                        string exe = obj["ExecutablePath"]?.ToString() ?? string.Empty;
                        string cmd = obj["CommandLine"]?.ToString() ?? string.Empty;
                        wmiMeta[(int)pid] = (ppid, exe, cmd);
                    }
                }
            }
        }
        catch
        {
            // Fallback gracefully to Process API only if WMI fails
        }

        foreach (var proc in matchedPids)
        {
            try
            {
                wmiMeta.TryGetValue(proc.Id, out var meta);
                string exePath = meta.ExePath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    try { exePath = proc.MainModule?.FileName ?? string.Empty; } catch { }
                }

                DateTimeOffset startUtc = DateTimeOffset.UtcNow;
                try { startUtc = proc.StartTime.ToUniversalTime(); } catch { }

                string title = string.Empty;
                try { title = proc.MainWindowTitle ?? string.Empty; } catch { }

                candidates.Add(new RawProcessInfo(
                    ProcessId: proc.Id,
                    ParentProcessId: meta.ParentPid,
                    ProcessName: proc.ProcessName,
                    ExecutablePath: exePath,
                    CommandLine: meta.CmdLine ?? string.Empty,
                    MainWindowTitle: title,
                    StartedUtc: startUtc));
            }
            catch
            {
                // Process exited cleanly mid-scan
            }
            finally
            {
                proc.Dispose();
            }
        }

        return candidates;
    }
}
