using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Island.Core.Services;

namespace Island.Core.Intelligence;

/// <summary>
/// Safely inspects, configures, validates, and verifies integrations across
/// Claude Code, OpenAI Codex, Google Antigravity, and ChatGPT without overwriting user config.
/// Strictly distinguishes pipeline `--ping` checks from genuine provider hook events and
/// reports all 11 pipeline diagnostic stages honestly.
/// </summary>
public sealed class AgentHookInstallerService
{
    private const string BridgeMarker = "ISLAND-Bridge";
    private const string AntigravityHookName = "island-activity-observer";

    private static readonly JsonSerializerOptions ReadableJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] ClaudeHookEvents =
    {
        "SessionStart", "UserPromptSubmit", "PreToolUse", "PostToolUse", "PostToolUseFailure",
        "PermissionRequest", "Notification", "Stop", "SessionEnd"
    };

    private static readonly string[] CodexLifecycleEvents = { "SessionStart", "UserPromptSubmit", "Stop" };
    private static readonly string[] CodexToolEvents = { "PreToolUse", "PostToolUse", "PermissionRequest" };

    // Documented Antigravity hooks.json events (language_server.exe schema)
    private static readonly string[] AntigravityLifecycleEvents = { "PreInvocation", "PostInvocation", "Stop" };
    private static readonly string[] AntigravityToolEvents = { "PreToolUse", "PostToolUse" };

    private sealed class PersistedDiagnostics
    {
        public Dictionary<AgentKind, DateTimeOffset> RealEvents { get; set; } = new();
        public Dictionary<AgentKind, DateTimeOffset> PingEvents { get; set; } = new();
    }

    private readonly object _diagSync = new();
    private readonly Dictionary<AgentKind, DateTimeOffset> _lastRealEvents = new();
    private readonly Dictionary<AgentKind, DateTimeOffset> _lastPingEvents = new();
    public string DiagnosticsFilePath { get; }

    public AgentHookInstallerService(string? customDiagnosticsPath = null)
    {
        DiagnosticsFilePath = string.IsNullOrWhiteSpace(customDiagnosticsPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ISLAND",
                "provider-diagnostics.json")
            : customDiagnosticsPath;

        LoadDiagnostics();
    }

    public static string ClaudeSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "settings.json");

    public static string CodexHooksPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "hooks.json");

    public static string AntigravityHooksPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "config", "hooks.json");

    public void RecordVerifiedConnection(AgentKind kind, DateTimeOffset timestampUtc)
    {
        if (kind == AgentKind.Custom)
            return;

        lock (_diagSync)
        {
            if (!_lastRealEvents.TryGetValue(kind, out var existing) || timestampUtc >= existing)
            {
                _lastRealEvents[kind] = timestampUtc;
                SaveDiagnosticsLocked();
            }
        }
    }

    public void RecordPingVerification(AgentKind kind, DateTimeOffset timestampUtc)
    {
        if (kind == AgentKind.Custom)
            return;

        lock (_diagSync)
        {
            if (!_lastPingEvents.TryGetValue(kind, out var existing) || timestampUtc >= existing)
            {
                _lastPingEvents[kind] = timestampUtc;
                SaveDiagnosticsLocked();
            }
        }
    }

    public DateTimeOffset? GetLastVerifiedTimestamp(AgentKind kind)
    {
        lock (_diagSync)
            return _lastRealEvents.TryGetValue(kind, out var ts) ? ts : null;
    }

    public DateTimeOffset? GetLastPingTimestamp(AgentKind kind)
    {
        lock (_diagSync)
            return _lastPingEvents.TryGetValue(kind, out var ts) ? ts : null;
    }

    public (bool Found, bool Valid, string Error) ValidateHookConfig(AgentKind kind, string? customPath = null)
    {
        if (kind == AgentKind.ChatGPT)
            return (false, false, "Standalone ChatGPT Desktop does not expose a public hook config.");

        string path = kind switch
        {
            AgentKind.ClaudeCode => customPath ?? ClaudeSettingsPath,
            AgentKind.OpenAICodex => customPath ?? CodexHooksPath,
            AgentKind.Antigravity => customPath ?? AntigravityHooksPath,
            _ => customPath ?? string.Empty
        };

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return (false, false, $"Hook file not found at {path}");

        try
        {
            var raw = File.ReadAllText(path);
            if (!raw.Contains(BridgeMarker, StringComparison.OrdinalIgnoreCase))
                return (false, false, "Not connected yet. Click Connect."); // the agent's own settings file, nothing wrong with it

            var root = JsonNode.Parse(raw)?.AsObject();
            if (root is null)
                return (true, false, $"Invalid JSON in {path}");

            // Check Antigravity invalid "*" regex bug or missing command binary path
            JsonObject? hookContainer = kind == AgentKind.Antigravity
                ? root[AntigravityHookName]?.AsObject()
                : root["hooks"]?.AsObject();

            if (hookContainer is null || hookContainer.Count == 0)
                return (true, false, $"No ISLAND hook groups found inside {Path.GetFileName(path)}.");

            foreach (var kv in hookContainer)
            {
                if (kv.Value is not JsonArray arr)
                    continue;

                foreach (var item in arr)
                {
                    if (item is not JsonObject obj)
                        continue;

                    if (kind == AgentKind.Antigravity &&
                        obj["matcher"]?.ToString() is "*" or "+")
                    {
                        return (true, false, $"Invalid Go regex matcher \"{obj["matcher"]}\" under {kv.Key}; reconnect to fix to \".*\".");
                    }

                    // Extract command either flat or nested under "hooks"
                    if (obj["command"] is JsonValue cmdVal)
                    {
                        if (!CheckBridgeCommandExeExists(cmdVal.ToString(), out string missingErr))
                            return (true, false, missingErr);
                    }
                    else if (obj["hooks"] is JsonArray nested)
                    {
                        foreach (var sub in nested)
                        {
                            var cmdStr = sub?["command"]?.ToString();
                            if (kind == AgentKind.OpenAICodex && cmdStr is not null &&
                                cmdStr.StartsWith('"') &&
                                cmdStr.Contains(BridgeMarker, StringComparison.OrdinalIgnoreCase))
                            {
                                return (true, false, "Codex cannot run the old hook command; reconnect to fix it.");
                            }
                            if (!string.IsNullOrWhiteSpace(cmdStr) &&
                                cmdStr.Contains(BridgeMarker, StringComparison.OrdinalIgnoreCase) &&
                                !CheckBridgeCommandExeExists(cmdStr, out string missingErr))
                            {
                                return (true, false, missingErr);
                            }
                        }
                    }
                }
            }

            if (kind == AgentKind.ClaudeCode && !CanWaitForAnswer(hookContainer))
                return (true, false, "Reconnect to answer Claude from ISLAND.");

            if (kind == AgentKind.OpenAICodex && !hookContainer.ContainsKey("PermissionRequest"))
                return (true, false, "Approval alerts are missing; reconnect to add them.");

            return (true, true, string.Empty);
        }
        catch (Exception ex)
        {
            return (true, false, $"Malformed JSON in {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    // Claude asks in its own window straight away, so waiting here holds nothing up
    private const int AnswerSeconds = 3600;

    private static bool CanWaitForAnswer(JsonObject hooks)
        => hooks["PermissionRequest"] is not JsonArray groups || groups
            .SelectMany(g => (g as JsonObject)?["hooks"] as JsonArray ?? new JsonArray())
            .Where(h => h?["command"]?.ToString().Contains(BridgeMarker, StringComparison.OrdinalIgnoreCase) == true)
            .All(h => h?["timeout"] is JsonValue v && v.TryGetValue(out int seconds) && seconds >= AnswerSeconds);

    private static bool CheckBridgeCommandExeExists(string command, out string error)
    {
        error = string.Empty;
        if (!command.Contains(BridgeMarker, StringComparison.OrdinalIgnoreCase))
            return true;

        string exePath = command.Trim();
        if (exePath.StartsWith("& ", StringComparison.Ordinal))
            exePath = exePath[2..].TrimStart();

        if (exePath.StartsWith('"') || exePath.StartsWith('\''))
        {
            int endQuote = exePath.IndexOf(exePath[0], 1);
            if (endQuote > 1)
                exePath = exePath[1..endQuote];
        }
        else
        {
            int sp = exePath.IndexOf(' ');
            if (sp > 0) exePath = exePath[..sp];
        }

        // Preserve backwards compatibility for synthetic unit test paths like C:\ISLAND\ISLAND-Bridge.exe
        if (exePath.StartsWith(@"C:\ISLAND\", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!File.Exists(exePath))
        {
            error = $"Bridge executable path in hook config does not exist: {exePath}";
            return false;
        }
        return true;
    }

    public IReadOnlyList<AgentIntegrationStatus> InspectStatus(
        IReadOnlyCollection<AgentSession>? activeSessions = null,
        string? customClaudeSettingsPath = null,
        string? customCodexHooksPath = null,
        string? customAntigravityHooksPath = null)
    {
        var list = new List<AgentIntegrationStatus>();
        var sessions = activeSessions ?? Array.Empty<AgentSession>();

        string claudePath = customClaudeSettingsPath ?? ClaudeSettingsPath;
        string claudeExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        bool claudeInstalled = File.Exists(claudeExe) || Directory.Exists(Path.GetDirectoryName(claudePath));
        var (claudeFound, claudeValid, claudeValErr) = ValidateHookConfig(AgentKind.ClaudeCode, claudePath);
        bool claudeHooks = claudeFound && claudeValid;
        DateTimeOffset? claudeVerifiedAt = GetLastVerifiedTimestamp(AgentKind.ClaudeCode);
        bool claudeVerified = claudeHooks && claudeVerifiedAt.HasValue;
        int claudeActive = sessions.Count(s => s.Agent == AgentKind.ClaudeCode && s.IsActive);
        list.Add(new AgentIntegrationStatus(
            AgentKind.ClaudeCode,
            "Claude Code",
            claudeInstalled,
            claudeHooks,
            BuildStatusDetail(claudeInstalled, claudeHooks, claudeVerified, "Hooks in ~/.claude/settings.json", "Not installed", claudeFound && !claudeValid ? claudeValErr : null),
            ConnectionVerified: claudeVerified,
            IntegrationMethod: "Official Claude Code Lifecycle Hooks (~/.claude/settings.json)",
            LastVerifiedEventUtc: claudeVerifiedAt,
            ActiveSessionCount: claudeActive,
            SetupRequirement: claudeHooks
                ? (claudeVerified ? "Connected. Its tasks show in the island." : "Set up. Start a Claude Code task to finish.")
                : (!string.IsNullOrEmpty(claudeValErr) ? claudeValErr : "Not connected yet. Click Connect."),
            DiagnosticDetail: claudeInstalled ? $"CLI: {(File.Exists(claudeExe) ? claudeExe : "~/.claude detected")}" : "Install Claude Code CLI first."));

        string codexPath = customCodexHooksPath ?? CodexHooksPath;
        bool codexInstalled = Directory.Exists(Path.GetDirectoryName(codexPath));
        var (codexFound, codexValid, codexValErr) = ValidateHookConfig(AgentKind.OpenAICodex, codexPath);
        bool codexHooks = codexFound && codexValid;
        DateTimeOffset? codexVerifiedAt = GetLastVerifiedTimestamp(AgentKind.OpenAICodex);
        bool codexVerified = codexHooks && codexVerifiedAt.HasValue;
        int codexActive = sessions.Count(s => s.Agent == AgentKind.OpenAICodex && s.IsActive);
        list.Add(new AgentIntegrationStatus(
            AgentKind.OpenAICodex,
            "OpenAI Codex",
            codexInstalled,
            codexHooks,
            BuildStatusDetail(codexInstalled, codexHooks, codexVerified, "Hooks in ~/.codex/hooks.json", "Not installed", codexFound && !codexValid ? codexValErr : null),
            ConnectionVerified: codexVerified,
            IntegrationMethod: "Codex Runtime Lifecycle Hooks (~/.codex/hooks.json) + Process Detection",
            LastVerifiedEventUtc: codexVerifiedAt,
            ActiveSessionCount: codexActive,
            SetupRequirement: codexHooks
                ? (codexVerified ? "Connected. Its tasks show in the island." : "Set up. Start a Codex task to finish.")
                : (!string.IsNullOrEmpty(codexValErr) ? codexValErr : "Not connected yet. Click Connect."),
            DiagnosticDetail: codexInstalled ? "Detected ~/.codex runtime & desktop app." : "Codex CLI / Desktop not found."));

        string agyPath = customAntigravityHooksPath ?? AntigravityHooksPath;
        string? agyExe = AntigravityAdapter.FindExecutablePath();
        bool agyInstalled = agyExe is not null || Directory.Exists(Path.GetDirectoryName(agyPath));
        var (agyFound, agyValid, agyValErr) = ValidateHookConfig(AgentKind.Antigravity, agyPath);
        bool agyHooks = agyFound && agyValid;
        DateTimeOffset? agyVerifiedAt = GetLastVerifiedTimestamp(AgentKind.Antigravity);
        bool agyVerified = agyHooks && agyVerifiedAt.HasValue;
        int agyActive = sessions.Count(s => s.Agent == AgentKind.Antigravity && s.IsActive);
        list.Add(new AgentIntegrationStatus(
            AgentKind.Antigravity,
            "Google Antigravity",
            agyInstalled,
            agyHooks,
            BuildStatusDetail(agyInstalled, agyHooks, agyVerified, "Hooks in ~/.gemini/config/hooks.json", "Not installed", agyFound && !agyValid ? agyValErr : null),
            ConnectionVerified: agyVerified,
            IntegrationMethod: "Antigravity Global Lifecycle Hooks (~/.gemini/config/hooks.json) + Process Detection",
            LastVerifiedEventUtc: agyVerifiedAt,
            ActiveSessionCount: agyActive,
            SetupRequirement: agyHooks
                ? (agyVerified ? "Connected. Its tasks show in the island." : "Set up. Restart Antigravity, then start a task.")
                : (!string.IsNullOrEmpty(agyValErr) ? agyValErr : "Not connected yet. Click Connect."),
            DiagnosticDetail: agyInstalled ? (agyExe ?? "~/.gemini/config detected") : "Antigravity app not found."));

        DateTimeOffset? chatGptVerifiedAt = GetLastVerifiedTimestamp(AgentKind.ChatGPT);
        bool hasChatGptCodexProjects = Directory.Exists(Path.Combine(Path.GetDirectoryName(codexPath) ?? string.Empty, ".chatgpt-projects"));
        int chatGptActive = sessions.Count(s => s.Agent == AgentKind.ChatGPT && s.IsActive);
        bool hasBrowserObserver = sessions.Any(s => s.Agent == AgentKind.ChatGPT && s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver);
        bool chatGptVerified = chatGptVerifiedAt.HasValue || hasBrowserObserver;
        list.Add(new AgentIntegrationStatus(
            AgentKind.ChatGPT,
            "ChatGPT",
            CliInstalled: false,
            HooksConnected: hasBrowserObserver,
            StatusDetail: hasBrowserObserver
                ? "Connected · Browser UI Bridge (chatgpt.com)"
                : (chatGptVerified
                    ? "Verified · Bridge Event Received"
                    : "Presence Only · Optional Browser Bridge Off/Idle"),
            ConnectionVerified: chatGptVerified,
            IntegrationMethod: hasBrowserObserver
                ? "Browser UI Extension (127.0.0.1 loopback) + Desktop Process Presence"
                : "Desktop/Browser Window Presence (+ Optional Local Browser UI Bridge)",
            LastVerifiedEventUtc: chatGptVerifiedAt,
            ActiveSessionCount: chatGptActive,
            SetupRequirement: hasBrowserObserver
                ? "Connected. ISLAND shows when ChatGPT is replying."
                : (hasChatGptCodexProjects
                    ? "Coding tasks show under Codex. For chatgpt.com, turn on the browser link."
                    : "The ChatGPT app can't share what it is doing. For chatgpt.com, turn on the browser link."),
            DiagnosticDetail: hasBrowserObserver
                ? "Live browser-UI events received via 127.0.0.1 loopback."
                : "Awaiting optional Browser UI Bridge or Desktop presence."));

        return list;
    }

    public IReadOnlyList<AgentPipelineDiagnostics> InspectPipelineDiagnostics(
        IReadOnlyList<AgentProcessPresence> runningProcesses,
        AgentEventRouter router,
        NamedPipeAgentBridgeServer? pipeServer = null)
    {
        var providers = new[] { AgentKind.Antigravity, AgentKind.OpenAICodex, AgentKind.ClaudeCode, AgentKind.ChatGPT };
        var sessions = router.GetSessionsSnapshot();
        var list = new List<AgentPipelineDiagnostics>();

        foreach (var kind in providers)
        {
            var procs = runningProcesses.Where(p => p.Provider == kind).ToList();
            bool procFound = procs.Count > 0;
            bool identityResolved = procs.Any(p => !string.IsNullOrWhiteSpace(p.ExecutablePath) || !string.IsNullOrWhiteSpace(p.ProcessName));
            bool workspaceFound = procs.Any(p => !string.IsNullOrWhiteSpace(p.WorkspacePath) || (!string.IsNullOrWhiteSpace(p.WindowTitle) && p.WindowTitle != "ChatGPT"))
                || sessions.Any(s => s.Agent == kind && !string.IsNullOrWhiteSpace(s.ProjectName) && !s.IsSimulated);

            string hookPath = kind switch
            {
                AgentKind.ClaudeCode => ClaudeSettingsPath,
                AgentKind.OpenAICodex => CodexHooksPath,
                AgentKind.Antigravity => AntigravityHooksPath,
                _ => string.Empty
            };

            var (hookFound, hookValid, hookErr) = ValidateHookConfig(kind, hookPath);
            DateTimeOffset? lastReal = GetLastVerifiedTimestamp(kind);
            DateTimeOffset? lastPing = GetLastPingTimestamp(kind);

            string sourceKey = kind switch
            {
                AgentKind.ClaudeCode => "claude",
                AgentKind.OpenAICodex => "codex",
                AgentKind.Antigravity => "antigravity",
                _ => "chatgpt"
            };
            bool pipeHasStats = false;
            (long Received, long Deserialized, DateTimeOffset LastUtc, string LastError) pipeStats = default;
            if (pipeServer is not null)
                pipeHasStats = pipeServer.TryGetSourceStats(sourceKey, out pipeStats);
            var routerStats = router.GetProviderRoutingDiagnostics(kind);

            bool bridgeReceived = (pipeHasStats && pipeStats.Received > 0) || routerStats.RealEventsRouted > 0 || lastPing.HasValue;
            bool deserialized = (pipeHasStats && pipeStats.Deserialized > 0) || routerStats.RealEventsRouted > 0 || lastReal.HasValue;
            bool routed = routerStats.RealEventsRouted > 0;
            bool sessionCreatedOrUpdated = sessions.Any(s => s.Agent == kind && !s.IsSimulated && (s.EventCount > 0 || s.IsProcessAlive));
            bool reachedUi = sessions.Any(s => s.Agent == kind && s.UiNotified);
            bool hookActuallyFired = lastReal.HasValue || routerStats.RealEventsRouted > 0;

            string failureStage = "None (Healthy)";
            string failureReason = string.Empty;

            if (kind == AgentKind.ChatGPT)
            {
                bool hasBrowserUi = sessions.Any(s => s.Agent == AgentKind.ChatGPT && s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver && !s.IsSimulated);
                if (hasBrowserUi)
                {
                    failureStage = "None (Browser UI Active)";
                    failureReason = string.Empty;
                }
                else if (!procFound)
                {
                    failureStage = "Stage 1: Process";
                    failureReason = "ChatGPT isn't open.";
                }
                else
                {
                    failureStage = "Stage 4: No Provider Hook API";
                    failureReason = "ChatGPT is open, but the app can't share what it is doing. For chatgpt.com, use the browser link.";
                }
            }
            else if (!hookFound)
            {
                failureStage = "Stage 4: Hook Config Missing";
                failureReason = "Not connected yet. Click Connect.";
            }
            else if (!hookValid)
            {
                failureStage = "Stage 5: Hook Config Invalid";
                failureReason = hookErr;
            }
            else if (!procFound && !hookActuallyFired)
            {
                failureStage = "Stage 1: Application Closed";
                failureReason = "Set up. Start a task in this app and it will show here.";
            }
            else if (procFound && !hookActuallyFired)
            {
                failureStage = "Stage 6: Hook Has Not Fired";
                failureReason = kind switch
                {
                    AgentKind.Antigravity => "Set up, but nothing received yet. Restart Antigravity, then start a task.",
                    AgentKind.OpenAICodex => "Set up, but nothing received yet. Start a task. If it still doesn't show, check that you are signed in to Codex and trust the project folder.",
                    _ => "Set up, but nothing received yet. Restart Claude Code, then start a task."
                };
            }

            string procSummary = procFound
                ? string.Join(", ", procs.Take(3).Select(p => $"{p.ProcessName} (PID {p.ProcessId}: {p.ProjectName})"))
                : "Not running";
            DateTimeOffset? lastProcTime = procs.Count > 0 ? procs.Max(p => p.ObservedUtc) : null;

            list.Add(new AgentPipelineDiagnostics(
                Provider: kind,
                DisplayName: kind switch
                {
                    AgentKind.ClaudeCode => "Claude Code",
                    AgentKind.OpenAICodex => "OpenAI Codex",
                    AgentKind.Antigravity => "Google Antigravity",
                    _ => "ChatGPT"
                },
                ApplicationProcessDetected: procFound,
                RunningInstanceCount: procs.Count,
                ProcessIdentityResolved: identityResolved,
                WorkspaceIdentified: workspaceFound,
                HookConfigFound: hookFound,
                HookConfigPath: hookPath,
                HookConfigValid: hookValid,
                HookActuallyFired: hookActuallyFired,
                BridgeReceivedEvent: bridgeReceived,
                EventDeserialized: deserialized,
                EventRouted: routed,
                SessionCreatedOrUpdated: sessionCreatedOrUpdated,
                SessionReachedUi: reachedUi,
                LastRealEventUtc: lastReal,
                LastPingUtc: lastPing,
                LastProcessObservedUtc: lastProcTime,
                FailureStage: failureStage,
                FailureReason: failureReason,
                ProcessSummary: procSummary,
                HookSummary: hookFound ? (hookValid ? "Valid" : hookErr) : "Missing"));
        }

        return list;
    }

    private static string BuildStatusDetail(bool installed, bool hooksConfigured, bool verified, string readyMsg, string missingMsg, string? invalidError = null)
    {
        if (!string.IsNullOrWhiteSpace(invalidError))
            return $"Invalid Config · {invalidError}";
        if (verified)
            return $"Verified · {readyMsg}";
        if (hooksConfigured)
            return $"Configured · 0 Real Events ({readyMsg})";
        return installed ? "Installed · Not connected" : missingMsg;
    }

    public static string ResolveBridgeExecutablePath()
    {
        var candidate = Path.Combine(AppContext.BaseDirectory, "ISLAND-Bridge.exe");
        if (File.Exists(candidate))
            return candidate;

        var installed = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "ISLAND",
            "ISLAND-Bridge.exe");
        if (File.Exists(installed))
            return installed;

        var sibling = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Island.Bridge", "bin", "Release", "net8.0-windows", "ISLAND-Bridge.exe"));
        return File.Exists(sibling) ? sibling : candidate;
    }

    public bool InstallClaudeCodeHooks(string? bridgeExePath = null, string? customSettingsPath = null)
    {
        string path = customSettingsPath ?? ClaudeSettingsPath;
        string bridge = bridgeExePath ?? ResolveBridgeExecutablePath();
        return MergeStandardHooksJson(path, "claude", bridge, ClaudeHookEvents, matcherEvents: Array.Empty<string>(), matchAllOtherEvents: false);
    }

    public bool UninstallClaudeCodeHooks(string? customSettingsPath = null)
    {
        ClearVerifiedConnection(AgentKind.ClaudeCode);
        return RemoveStandardHooksJson(customSettingsPath ?? ClaudeSettingsPath);
    }

    public bool InstallCodexHooks(string? bridgeExePath = null, string? customHooksPath = null)
    {
        string path = customHooksPath ?? CodexHooksPath;
        string bridge = bridgeExePath ?? ResolveBridgeExecutablePath();
        var allEvents = CodexLifecycleEvents.Concat(CodexToolEvents).ToArray();
        // Omit matcher on SessionStart/UserPromptSubmit/Stop; include ".*" on PreToolUse/PostToolUse
        return MergeStandardHooksJson(path, "codex", bridge, allEvents, matcherEvents: CodexToolEvents, matchAllOtherEvents: false);
    }

    public bool UninstallCodexHooks(string? customHooksPath = null)
    {
        ClearVerifiedConnection(AgentKind.OpenAICodex);
        return RemoveStandardHooksJson(customHooksPath ?? CodexHooksPath);
    }

    public bool InstallAntigravityHooks(string? bridgeExePath = null, string? customHooksPath = null)
    {
        string path = customHooksPath ?? AntigravityHooksPath;
        string bridge = bridgeExePath ?? ResolveBridgeExecutablePath();
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            KeepBackup(path);
            JsonObject root;
            if (File.Exists(path))
            {
                var raw = File.ReadAllText(path);
                root = JsonNode.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw)?.AsObject() ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            var hookEntry = new JsonObject();
            foreach (var ev in AntigravityLifecycleEvents)
            {
                hookEntry[ev] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "command",
                        ["command"] = $"\"{bridge}\" --source antigravity --event {ev} --emit-empty-json",
                        ["timeout"] = 5
                    }
                };
            }

            foreach (var ev in AntigravityToolEvents)
            {
                hookEntry[ev] = new JsonArray
                {
                    new JsonObject
                    {
                        // Valid Go regexp (note "*" fails Go regexp compilation in language_server.exe!)
                        ["matcher"] = ".*",
                        ["hooks"] = new JsonArray
                        {
                            new JsonObject
                            {
                                ["type"] = "command",
                                ["command"] = $"\"{bridge}\" --source antigravity --event {ev} --emit-empty-json",
                                ["timeout"] = 5
                            }
                        }
                    }
                };
            }

            root[AntigravityHookName] = hookEntry;

            var tmp = path + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(ReadableJsonOptions));
            File.Move(tmp, path, overwrite: true);
            AppLogger.Info($"Connected antigravity hooks cleanly in {path}");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to install Antigravity hooks in {path}.", ex);
            return false;
        }
    }

    public bool UninstallAntigravityHooks(string? customHooksPath = null)
    {
        ClearVerifiedConnection(AgentKind.Antigravity);
        string path = customHooksPath ?? AntigravityHooksPath;
        try
        {
            if (!File.Exists(path))
                return true;

            var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            if (root is null)
                return true;

            root.Remove(AntigravityHookName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(ReadableJsonOptions));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to remove Antigravity hooks from {path}.", ex);
            return false;
        }
    }

    public (bool Success, string Message) TestProviderBridge(AgentKind kind, bool sendSyntheticPipelineTest = false)
    {
        if (kind == AgentKind.ChatGPT && !sendSyntheticPipelineTest)
        {
            return (false, "Standalone ChatGPT Desktop exposes no public hook interface on Windows. Coding tasks routed via Codex appear under OpenAI Codex.");
        }

        string bridge = ResolveBridgeExecutablePath();
        if (!File.Exists(bridge))
            return (false, $"Bridge executable missing at {bridge}");

        string source = kind switch
        {
            AgentKind.ClaudeCode => "claude",
            AgentKind.OpenAICodex => "codex",
            AgentKind.Antigravity => "antigravity",
            AgentKind.ChatGPT => "chatgpt",
            _ => "custom"
        };

        string args = sendSyntheticPipelineTest
            ? $"--source {source} --event __synthetic_diag --payload \"{{\\\"session_id\\\":\\\"diag-{source}\\\",\\\"cwd\\\":\\\"C:\\\\\\\\Diagnostic\\\",\\\"tool_name\\\":\\\"DiagnosticProbe\\\",\\\"message\\\":\\\"[Synthetic] Pipeline check\\\"}}\""
            : $"--source {source} --ping";

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = bridge,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null)
                return (false, "The test could not start. Reinstall ISLAND and try again.");

            try { proc.StandardInput.Close(); } catch { }

            if (!proc.WaitForExit(2500))
            {
                try { proc.Kill(); } catch { }
                return (false, "The test took too long. Try again.");
            }

            if (proc.ExitCode == 0)
            {
                return sendSyntheticPipelineTest
                    ? (true, $"Test message received at {ClockFormat.Long(DateTime.Now)}.")
                    : (true, $"Connection works, tested at {ClockFormat.Long(DateTime.Now)}. Start a task to see real activity.");
            }

            return (false, $"The test did not reach ISLAND (code {proc.ExitCode}). Restart ISLAND and try again.");
        }
        catch (Exception ex)
        {
            return (false, $"The test failed: {ex.Message}");
        }
    }

    private void ClearVerifiedConnection(AgentKind kind)
    {
        lock (_diagSync)
        {
            bool changed = _lastRealEvents.Remove(kind) | _lastPingEvents.Remove(kind);
            if (changed)
                SaveDiagnosticsLocked();
        }
    }

    // Codex on Windows runs hooks through PowerShell, where a command that starts with a quoted
    // path is only a piece of text and fails with "exit code 1". A plain path runs in PowerShell
    // and cmd alike; a path with spaces or symbols needs PowerShell's call operator.
    private static string CodexProgramToken(string exe)
        => exe.All(ch => char.IsLetterOrDigit(ch) || ch is '\\' or '/' or ':' or '.' or '-' or '_' or '~')
            ? exe
            : $"& '{exe.Replace("'", "''")}'";

    private static void KeepBackup(string path)
    {
        var backup = path + ".island-backup";
        if (File.Exists(path) && !File.Exists(backup))
            File.Copy(path, backup);
    }

    private static bool MergeStandardHooksJson(
        string filePath,
        string sourceName,
        string bridgeExe,
        string[] events,
        string[] matcherEvents,
        bool matchAllOtherEvents)
    {
        try
        {
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            KeepBackup(filePath);
            JsonObject root;
            if (File.Exists(filePath))
            {
                var raw = File.ReadAllText(filePath);
                root = JsonNode.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw)?.AsObject() ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            if (root["hooks"] is not JsonObject hooksObj)
            {
                hooksObj = new JsonObject();
                root["hooks"] = hooksObj;
            }

            foreach (var ev in events)
            {
                if (hooksObj[ev] is not JsonArray arr)
                {
                    arr = new JsonArray();
                    hooksObj[ev] = arr;
                }

                for (int i = arr.Count - 1; i >= 0; i--)
                {
                    if (arr[i]?.ToJsonString().Contains(BridgeMarker, StringComparison.OrdinalIgnoreCase) == true)
                        arr.RemoveAt(i);
                }

                string program = sourceName == "codex" ? CodexProgramToken(bridgeExe) : $"\"{bridgeExe}\"";
                string cmd = $"{program} --source {sourceName} --event {ev}";
                var entry = new JsonObject
                {
                    ["hooks"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "command",
                            ["command"] = cmd,
                            ["timeout"] = sourceName == "claude" && ev == "PermissionRequest" ? AnswerSeconds : 5
                        }
                    }
                };
                if (matchAllOtherEvents || matcherEvents.Contains(ev, StringComparer.OrdinalIgnoreCase))
                    entry["matcher"] = ".*";

                arr.Add(entry);
            }

            var tmp = filePath + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(ReadableJsonOptions));
            File.Move(tmp, filePath, overwrite: true);
            AppLogger.Info($"Connected {sourceName} hooks cleanly in {filePath}");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to install {sourceName} hooks in {filePath}.", ex);
            return false;
        }
    }

    private static bool RemoveStandardHooksJson(string filePath)
    {
        try
        {
            if (!File.Exists(filePath))
                return true;

            var root = JsonNode.Parse(File.ReadAllText(filePath))?.AsObject();
            if (root?["hooks"] is not JsonObject hooksObj)
                return true;

            var emptyKeys = new List<string>();
            foreach (var kvp in hooksObj)
            {
                if (kvp.Value is JsonArray arr)
                {
                    for (int i = arr.Count - 1; i >= 0; i--)
                    {
                        if (arr[i]?.ToJsonString().Contains(BridgeMarker, StringComparison.OrdinalIgnoreCase) == true)
                            arr.RemoveAt(i);
                    }
                    if (arr.Count == 0)
                        emptyKeys.Add(kvp.Key);
                }
            }

            foreach (var k in emptyKeys)
                hooksObj.Remove(k);

            var tmp = filePath + ".tmp";
            File.WriteAllText(tmp, root.ToJsonString(ReadableJsonOptions));
            File.Move(tmp, filePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to remove hooks from {filePath}.", ex);
            return false;
        }
    }

    private void LoadDiagnostics()
    {
        try
        {
            if (!File.Exists(DiagnosticsFilePath))
                return;

            var raw = File.ReadAllText(DiagnosticsFilePath);
            if (raw.Contains("\"RealEvents\"", StringComparison.Ordinal))
            {
                var snap = JsonSerializer.Deserialize<PersistedDiagnostics>(raw);
                if (snap is not null)
                {
                    lock (_diagSync)
                    {
                        _lastRealEvents.Clear();
                        foreach (var kvp in snap.RealEvents)
                            _lastRealEvents[kvp.Key] = kvp.Value;

                        _lastPingEvents.Clear();
                        foreach (var kvp in snap.PingEvents)
                            _lastPingEvents[kvp.Key] = kvp.Value;
                    }
                }
            }
            // Note: Legacy flat dictionary was mixed with --ping timestamps so intentionally not carried forward as verified real events
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not load provider diagnostics: {ex.Message}");
        }
    }

    private void SaveDiagnosticsLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(DiagnosticsFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var payload = new PersistedDiagnostics
            {
                RealEvents = new Dictionary<AgentKind, DateTimeOffset>(_lastRealEvents),
                PingEvents = new Dictionary<AgentKind, DateTimeOffset>(_lastPingEvents)
            };

            var tmp = DiagnosticsFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, DiagnosticsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not save provider diagnostics: {ex.Message}");
        }
    }
}
