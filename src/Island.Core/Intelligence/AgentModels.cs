using System.Text.Json;
using System.Text.Json.Serialization;

namespace Island.Core.Intelligence;

public enum AgentKind
{
    ClaudeCode = 0,
    OpenAICodex = 1,
    Custom = 2,
    Antigravity = 3,
    ChatGPT = 4
}

public enum AgentActivityState
{
    Initialising = 0,
    Working = 1,
    ReadingFiles = 2,
    EditingFiles = 3,
    RunningCommands = 4,
    RunningTests = 5,
    WaitingForApproval = 6,
    WaitingForUserInput = 7,
    Completed = 8,
    Failed = 9,
    Cancelled = 10,
    Disconnected = 11,
    Discovered = 12,
    Idle = 13,
    Unknown = 14,
    Composing = 15,
    Sending = 16,
    Generating = 17
}

public enum AgentDetectionMethod
{
    ProcessOnly = 0,
    HookEvents = 1,
    HybridConfirmed = 2,
    SyntheticDiagnostic = 3,
    BrowserUiObserver = 4
}

public enum AgentConfidence
{
    Unavailable = 0,
    ProcessOnly = 1,
    Confirmed = 2,
    SyntheticTest = 3
}

public sealed record AgentProcessPresence(
    string InstanceKey,
    AgentKind Provider,
    string ProviderDisplayName,
    int ProcessId,
    int? ParentProcessId,
    string ProcessName,
    string ExecutablePath,
    string WorkspacePath,
    string ProjectName,
    string WindowTitle,
    DateTimeOffset StartedUtc,
    DateTimeOffset ObservedUtc,
    bool IsDesktopHostOnly = false);

public sealed record AgentPipelineDiagnostics(
    AgentKind Provider,
    string DisplayName,
    bool ApplicationProcessDetected,
    int RunningInstanceCount,
    bool ProcessIdentityResolved,
    bool WorkspaceIdentified,
    bool HookConfigFound,
    string HookConfigPath,
    bool HookConfigValid,
    bool HookActuallyFired,
    bool BridgeReceivedEvent,
    bool EventDeserialized,
    bool EventRouted,
    bool SessionCreatedOrUpdated,
    bool SessionReachedUi,
    DateTimeOffset? LastRealEventUtc,
    DateTimeOffset? LastPingUtc,
    DateTimeOffset? LastProcessObservedUtc,
    string FailureStage,
    string FailureReason,
    string ProcessSummary,
    string HookSummary);

public enum AgentActionKind
{
    OpenProjectDirectory = 0,
    OpenActiveFile = 1,
    OpenTerminal = 2,
    OpenAgentApp = 3,
    CopyErrorMessage = 4,
    CopySessionInfo = 5
}

public sealed record AgentAction(
    AgentActionKind Kind,
    string Label,
    string Target,
    bool IsAvailable);

public sealed record RawAgentBridgeEnvelope
{
    public string Source { get; init; } = string.Empty;       // "claude", "codex", "antigravity", "chatgpt", "custom"
    public string HookEvent { get; init; } = string.Empty;    // e.g. "PreToolUse", "PostToolUse", "Stop"
    public string PayloadJson { get; init; } = "{}";
    /// <summary>The programs the agent runs under, nearest first. They lead to its window.</summary>
    public IReadOnlyList<int> HostProcesses { get; init; } = Array.Empty<int>();
    public DateTimeOffset ReceivedUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool IsSimulated { get; init; }
    public bool IsDiagnosticPing { get; init; }
    /// <summary>Set when the agent waits to hear whether it may go on.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AgentQuestion? Question { get; init; }
}

public sealed record AgentEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public AgentKind Agent { get; init; }
    public string AgentDisplayName { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public string WorkingDirectory { get; init; } = string.Empty;
    public string EventType { get; init; } = string.Empty;
    public AgentActivityState State { get; init; }
    public string ToolName { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string CommandLine { get; init; } = string.Empty;
    public string ModelName { get; init; } = string.Empty;
    public string LinkedSessionId { get; init; } = string.Empty;
    public bool ApprovalRequired { get; init; }
    public bool InputRequired { get; init; }

    /// <summary>The agent only reports that it has been sitting idle; it is not asking anything.</summary>
    [JsonIgnore]
    public bool IsIdleReminder { get; init; }
    public bool IsObserved { get; init; } = true;
    public string TaskSummary { get; init; } = string.Empty;
    public string ErrorMessage { get; init; } = string.Empty;
    public string TestOutcome { get; init; } = string.Empty;
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool IsSimulated { get; init; }
    public bool? TabActive { get; init; }
    public string ConversationKey { get; init; } = string.Empty;
    public double? ReportedProgressPercent { get; init; }
    public int? CompletedSteps { get; init; }
    public int? TotalSteps { get; init; }
    public string TaskTitle { get; init; } = string.Empty;
    public IReadOnlyList<string> ReportedRemainingMilestones { get; init; } = Array.Empty<string>();

    public string SessionKey => $"{Agent}:{SessionId}";
}

public enum ProgressConfidenceMode
{
    Unavailable = 0,
    Indeterminate = 1,
    Determinate = 2,
    Exact = 3,
    Completed = 4,
    Failed = 5
}

public sealed record AgentTaskProgress(
    double? Percent,
    bool IsIndeterminate,
    int? CompletedSteps,
    int? TotalSteps,
    string CurrentMilestone,
    IReadOnlyList<string> CompletedMilestones,
    IReadOnlyList<string> RemainingMilestones,
    TimeSpan? EstimatedRemaining,
    string CompletionEstimateText,
    string ProgressSource,
    ProgressConfidenceMode ConfidenceMode = ProgressConfidenceMode.Indeterminate);

public sealed record AgentOverviewCounts(
    int AppsOpenCount,
    int WorkingCount,
    int WaitingCount,
    int CompletedCount)
{
    public string HeaderText
    {
        get
        {
            var parts = new List<string>
            {
                AppsOpenCount == 1 ? "1 APP OPEN" : $"{AppsOpenCount} APPS OPEN",
                $"{WorkingCount} WORKING"
            };
            if (WaitingCount > 0)
                parts.Add($"{WaitingCount} WAITING");
            return string.Join(" · ", parts);
        }
    }
}

public sealed class AgentSession
{
    public string SessionKey { get; init; } = string.Empty;
    public AgentKind Agent { get; init; }
    public string AgentDisplayName { get; init; } = string.Empty;
    public string SessionId { get; init; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public AgentActivityState State { get; set; } = AgentActivityState.Initialising;
    public string TaskTitle { get; set; } = string.Empty;
    public string TaskDescription { get; set; } = string.Empty;
    public string CurrentActivity { get; set; } = "Initialising";
    public string SummarizedActivity { get; set; } = "Initialising";
    public string LastActionLabel { get; set; } = string.Empty;
    public string ActiveFilePath { get; set; } = string.Empty;
    public string LastCommand { get; set; } = string.Empty;
    public string ModelName { get; set; } = string.Empty;
    public bool IsObserved { get; set; } = true;
    public string LastToolName { get; set; } = string.Empty;
    public string LastEventSummary { get; set; } = string.Empty;
    public string LastErrorMessage { get; set; } = string.Empty;
    public string TestOutcome { get; set; } = string.Empty;
    public string ApprovalStatus { get; set; } = "None";
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset TaskStartedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastMeaningfulEventUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public int TurnIndex { get; set; } = 1;
    public int EventCount { get; set; }
    public int RawEventsSuppressedCount { get; set; }
    public int ConsecutivePlanningCount { get; set; }
    public int ConsecutiveSameOperationCount { get; set; }
    public string LastConcreteOperationKey { get; set; } = string.Empty;
    public double? ProgressPercent { get; set; }
    public int? CompletedSteps { get; set; }
    public int? TotalSteps { get; set; }
    public string CurrentMilestone { get; set; } = string.Empty;
    public string ProgressSource { get; set; } = "Indeterminate";
    public TimeSpan? EstimatedRemaining { get; set; }
    public string CompletionEstimateText { get; set; } = "Completion time unavailable";
    public bool IsStale { get; set; }
    public bool IsSimulated { get; set; }
    public int? ProcessId { get; set; }
    public int? ParentProcessId { get; set; }
    public IReadOnlyList<int> HostProcesses { get; set; } = Array.Empty<int>();
    public string ExecutablePath { get; set; } = string.Empty;
    public string WindowTitle { get; set; } = string.Empty;
    public DateTimeOffset? LastObservedProcessUtc { get; set; }
    public bool IsProcessAlive { get; set; }
    public AgentDetectionMethod DetectionMethod { get; set; } = AgentDetectionMethod.HookEvents;
    public AgentConfidence Confidence { get; set; } = AgentConfidence.Confirmed;
    public bool TabActive { get; set; } = true;
    public string ConversationKey { get; set; } = string.Empty;
    public bool UiNotified { get; set; }
    public List<AgentEvent> RecentEvents { get; } = new();
    public List<string> ReadFiles { get; } = new();
    public List<string> ChangedFiles { get; } = new();
    public List<string> RecentCommands { get; } = new();
    public List<string> TestsExecuted { get; } = new();
    public List<string> CompletedMilestones { get; } = new();
    public List<string> RemainingMilestones { get; } = new();

    public AgentTaskProgress ProgressSnapshot
    {
        get
        {
            bool isBrowserUi = DetectionMethod == AgentDetectionMethod.BrowserUiObserver;
            double? safePct = State switch
            {
                AgentActivityState.Completed => isBrowserUi ? null : 100.0,
                AgentActivityState.Failed or AgentActivityState.Cancelled or AgentActivityState.Disconnected or AgentActivityState.Discovered or AgentActivityState.Unknown or AgentActivityState.Idle or AgentActivityState.Composing => null,
                _ => isBrowserUi
                    ? null
                    : (ProgressPercent is >= 0.0 and < 100.0 ? ProgressPercent : null)
            };
            ProgressConfidenceMode conf = State switch
            {
                AgentActivityState.Completed => ProgressConfidenceMode.Completed,
                AgentActivityState.Failed => ProgressConfidenceMode.Failed,
                AgentActivityState.Cancelled or AgentActivityState.Disconnected or AgentActivityState.Discovered or AgentActivityState.Unknown or AgentActivityState.Idle or AgentActivityState.Composing => ProgressConfidenceMode.Unavailable,
                _ when safePct.HasValue && CompletedSteps.HasValue && TotalSteps is > 0 => ProgressConfidenceMode.Exact,
                _ when safePct.HasValue => ProgressConfidenceMode.Determinate,
                _ when IsActive => ProgressConfidenceMode.Indeterminate,
                _ => ProgressConfidenceMode.Unavailable
            };
            return new AgentTaskProgress(
                Percent: safePct,
                IsIndeterminate: conf == ProgressConfidenceMode.Indeterminate,
                CompletedSteps: safePct.HasValue ? CompletedSteps : null,
                TotalSteps: safePct.HasValue ? TotalSteps : null,
                CurrentMilestone: string.IsNullOrWhiteSpace(CurrentMilestone) ? CompactStatusText : CurrentMilestone,
                CompletedMilestones: CompletedMilestones.ToList(),
                RemainingMilestones: RemainingMilestones.ToList(),
                EstimatedRemaining: !isBrowserUi && safePct.HasValue ? EstimatedRemaining : null,
                CompletionEstimateText: isBrowserUi
                    ? (State == AgentActivityState.Completed
                        ? $"Response completed {ClockFormat.Short(UpdatedUtc.LocalDateTime)}"
                        : (State == AgentActivityState.Failed ? "Response error" : "Live web activity (no ETA)"))
                    : (safePct.HasValue && !string.IsNullOrWhiteSpace(CompletionEstimateText)
                        ? CompletionEstimateText
                        : (State == AgentActivityState.Completed ? $"Completed {ClockFormat.Short(UpdatedUtc.LocalDateTime)}" : "Completion time unavailable")),
                ProgressSource: isBrowserUi ? "Browser UI" : (safePct.HasValue ? ProgressSource : conf.ToString()),
                ConfidenceMode: conf);
        }
    }

    public bool IsRecentlyCompleted(DateTimeOffset? nowUtc = null) =>
        State == AgentActivityState.Completed &&
        CompletedAtUtc.HasValue &&
        ((nowUtc ?? DateTimeOffset.UtcNow) - CompletedAtUtc.Value) <= TimeSpan.FromSeconds(25);

    public string DetectionLabel => DetectionMethod switch
    {
        AgentDetectionMethod.ProcessOnly => "App detected",
        AgentDetectionMethod.HybridConfirmed => "Live updates",
        AgentDetectionMethod.SyntheticDiagnostic => "Test",
        AgentDetectionMethod.BrowserUiObserver => "Browser UI (chatgpt.com)",
        _ => IsSimulated ? "Test" : "Live updates"
    };

    public string ConfidenceLabel => Confidence switch
    {
        AgentConfidence.Confirmed => "Confirmed",
        AgentConfidence.ProcessOnly => "Process Only",
        AgentConfidence.SyntheticTest => "Synthetic Test",
        _ => "Unavailable"
    };

    public bool IsActive => State is AgentActivityState.Initialising
        or AgentActivityState.Working
        or AgentActivityState.ReadingFiles
        or AgentActivityState.EditingFiles
        or AgentActivityState.RunningCommands
        or AgentActivityState.RunningTests
        or AgentActivityState.Sending
        or AgentActivityState.Generating
        or AgentActivityState.WaitingForApproval
        or AgentActivityState.WaitingForUserInput;

    public bool HasConfirmedTaskActivity =>
        !IsStale &&
        DetectionMethod is AgentDetectionMethod.HookEvents or AgentDetectionMethod.HybridConfirmed or AgentDetectionMethod.SyntheticDiagnostic or AgentDetectionMethod.BrowserUiObserver &&
        IsActive;

    public bool HasCompactBannerActivity(DateTimeOffset? nowUtc = null)
    {
        if (IsStale || DetectionMethod == AgentDetectionMethod.ProcessOnly)
            return false;

        if (HasConfirmedTaskActivity)
            return true;

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (DetectionMethod == AgentDetectionMethod.BrowserUiObserver && State == AgentActivityState.Composing)
            return TabActive && (now - UpdatedUtc) <= TimeSpan.FromSeconds(45);

        if (State == AgentActivityState.Completed)
            return (now - (CompletedAtUtc ?? UpdatedUtc)) <= TimeSpan.FromSeconds(10);

        if (State == AgentActivityState.Failed)
            return (now - UpdatedUtc) <= TimeSpan.FromSeconds(15);

        return false;
    }

    public bool IsWaiting => !IsStale && State is AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput;
    public bool IsActivelyWorking => HasConfirmedTaskActivity && !IsWaiting;

    public bool NeedsAttention => State is AgentActivityState.WaitingForApproval
        or AgentActivityState.WaitingForUserInput
        or AgentActivityState.Failed;

    public TimeSpan Elapsed
    {
        get
        {
            var anchor = TaskStartedUtc != default ? TaskStartedUtc : StartedUtc;
            var end = EndedUtc ?? DateTimeOffset.UtcNow;
            var d = end - anchor;
            return d > TimeSpan.Zero ? d : TimeSpan.Zero;
        }
    }

    public string FormattedElapsed
    {
        get
        {
            var e = Elapsed;
            return e.TotalHours >= 1
                ? $"{(int)e.TotalHours}:{e.Minutes:D2}:{e.Seconds:D2}"
                : $"{e.Minutes:D2}:{e.Seconds:D2}";
        }
    }

    public string GetRelativeLastEventText(DateTimeOffset? nowUtc = null)
    {
        if (DetectionMethod == AgentDetectionMethod.ProcessOnly && !LastMeaningfulEventUtc.HasValue)
            return "No hook events";

        var ts = LastMeaningfulEventUtc ?? UpdatedUtc;
        var diff = (nowUtc ?? DateTimeOffset.UtcNow) - ts;
        if (diff.TotalSeconds < 5)
            return "Just now";
        if (diff.TotalSeconds < 60)
            return $"{(int)diff.TotalSeconds} seconds ago";
        if (diff.TotalMinutes < 2)
            return "1 minute ago";
        if (diff.TotalMinutes < 60)
            return $"{(int)diff.TotalMinutes} minutes ago";
        return ClockFormat.Short(ts.LocalDateTime);
    }

    public void EnforceProgressInvariant()
    {
        if (DetectionMethod == AgentDetectionMethod.BrowserUiObserver)
        {
            ProgressPercent = null;
            EstimatedRemaining = null;
            CompletionEstimateText = State switch
            {
                AgentActivityState.Completed => "Response completed",
                AgentActivityState.Failed => "Response error",
                _ => "Live web activity (no ETA)"
            };
            ProgressSource = "Browser UI";
            return;
        }

        if (State == AgentActivityState.Completed)
        {
            ProgressPercent = 100.0;
            ProgressSource = "Completed";
            return;
        }

        if (!IsActive)
        {
            ProgressPercent = null;
            EstimatedRemaining = null;
            if (State == AgentActivityState.Failed)
                CompletionEstimateText = "Failed";
            else
                CompletionEstimateText = "Completion time unavailable";
            return;
        }

        // Strict invariant: NEVER display 100% while task is still running!
        if (ProgressPercent.HasValue && ProgressPercent.Value >= 100.0)
        {
            ProgressPercent = (CompletedSteps.HasValue && TotalSteps.HasValue && TotalSteps.Value > 1 && CompletedSteps.Value < TotalSteps.Value)
                ? Math.Min(99.0, CompletedSteps.Value * 100.0 / TotalSteps.Value)
                : null;
        }
        if (!ProgressPercent.HasValue)
        {
            EstimatedRemaining = null;
            CompletionEstimateText = "Completion time unavailable";
            ProgressSource = "Indeterminate";
        }
    }

    public string CompactStatusText => State switch
    {
        AgentActivityState.Initialising => "Starting",
        AgentActivityState.ReadingFiles => "Inspecting files",
        AgentActivityState.EditingFiles => "Editing files",
        AgentActivityState.RunningCommands => "Running command",
        AgentActivityState.RunningTests => "Running tests",
        AgentActivityState.WaitingForApproval => "Waiting for approval",
        AgentActivityState.WaitingForUserInput => "Waiting for input",
        AgentActivityState.Completed => "Completed",
        AgentActivityState.Failed => "Failed",
        AgentActivityState.Cancelled => "Cancelled",
        AgentActivityState.Disconnected => "Disconnected",
        AgentActivityState.Discovered => "App open",
        AgentActivityState.Composing => "Composing prompt",
        AgentActivityState.Sending => "Sending message",
        AgentActivityState.Generating => "Generating response",
        AgentActivityState.Idle => "Idle",
        AgentActivityState.Unknown => "Activity unknown",
        _ => "Working"
    };

    public string ConnectionStatus => IsActive
        ? (IsObserved ? "Connected · Live" : "Connected · Observed Process")
        : State.ToString();
}

public sealed record AgentNotification(
    string GroupKey,
    AgentKind Agent,
    string SessionKey,
    string Title,
    string Subtitle,
    AgentActivityState State,
    bool IsHighPriority,
    DateTimeOffset CreatedUtc);

public sealed class AgentHistoryEntry
{
    public string SessionKey { get; set; } = string.Empty;
    public AgentKind Agent { get; set; }
    public string AgentDisplayName { get; set; } = string.Empty;
    public string ProjectName { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string TaskTitle { get; set; } = string.Empty;
    public DateTimeOffset StartedUtc { get; set; }
    public DateTimeOffset? EndedUtc { get; set; }
    public double DurationSeconds { get; set; }
    public AgentActivityState FinalState { get; set; }
    public int EventCount { get; set; }
    public string LastSummary { get; set; } = string.Empty;
    public string LastError { get; set; } = string.Empty;
    public string TestOutcome { get; set; } = string.Empty;
    public bool IsSimulated { get; set; }
    public List<string> TimelineNotes { get; set; } = new();
}

public sealed record AgentIntegrationStatus(
    AgentKind Agent,
    string DisplayName,
    bool CliInstalled,
    bool HooksConnected,
    string StatusDetail,
    bool ConnectionVerified = false,
    string IntegrationMethod = "",
    DateTimeOffset? LastVerifiedEventUtc = null,
    int ActiveSessionCount = 0,
    string SetupRequirement = "",
    string DiagnosticDetail = "");

internal static class AgentJsonHelper
{
    /// <summary>Which helper agent an event is about, or empty for the main one.</summary>
    public static string AgentIdOf(string payloadJson)
    {
        try
        {
            using var json = JsonDocument.Parse(payloadJson);
            return GetString(json.RootElement, "agent_id");
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    public static string GetString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.String)
                    return prop.GetString()?.Trim() ?? string.Empty;
                if (prop.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    return prop.ToString();
            }
        }
        return string.Empty;
    }

    public static string GetFirstStringInArray(JsonElement root, string arrayName)
    {
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty(arrayName, out var arr) &&
            arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var v = item.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(v))
                        return v;
                }
            }
        }
        return string.Empty;
    }

    public static bool GetBool(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty(name, out var prop) &&
                prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return prop.GetBoolean();
            }
        }
        return false;
    }

    public static double? GetNullableDouble(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double d))
                    return d;
                if (prop.ValueKind == JsonValueKind.String && double.TryParse(prop.GetString(), out double ds))
                    return ds;
            }
        }
        return null;
    }

    public static int? GetNullableInt(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int n))
                    return n;
                if (prop.ValueKind == JsonValueKind.String && int.TryParse(prop.GetString(), out int ns))
                    return ns;
            }
        }
        return null;
    }

    public static long? GetLong(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var prop))
            {
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out long n))
                    return n;
                if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double d) && d >= 0 && d <= long.MaxValue)
                    return (long)d;
                if (prop.ValueKind == JsonValueKind.String && long.TryParse(prop.GetString(), out long ns))
                    return ns;
            }
        }
        return null;
    }

    public static IReadOnlyList<string> GetStringArray(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty(name, out var arr) &&
                arr.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        var val = item.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(val))
                            list.Add(val);
                    }
                }
                if (list.Count > 0)
                    return list;
            }
        }
        return Array.Empty<string>();
    }

    public static string DeriveProjectName(string cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd))
            return "Workspace";

        var trimmed = cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    public static string SanitizePathOrText(string value, int maxLen = 180)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        singleLine = RedactSensitiveTokens(singleLine);
        return singleLine.Length > maxLen ? singleLine[..maxLen] + "…" : singleLine;
    }

    public static string RedactSensitiveTokens(string input)
        => string.IsNullOrWhiteSpace(input) ? string.Empty : Island.Core.Utilities.SecretRedactor.Redact(input);

    public static bool LooksLikeTestCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        var lower = command.ToLowerInvariant();
        return lower.Contains("dotnet test")
            || lower.Contains("pytest")
            || lower.Contains("npm test")
            || lower.Contains("pnpm test")
            || lower.Contains("yarn test")
            || lower.Contains("cargo test")
            || lower.Contains("go test")
            || lower.Contains("vitest")
            || lower.Contains("jest")
            || lower.Contains("xunit");
    }

    public static bool TryExtractStepsArray(
        JsonElement container,
        out int? completedSteps,
        out int? totalSteps,
        out string activeStepTitle,
        out List<string> remainingSteps)
    {
        completedSteps = null;
        totalSteps = null;
        activeStepTitle = string.Empty;
        remainingSteps = new List<string>();

        if (container.ValueKind != JsonValueKind.Object)
            return false;

        foreach (var propName in new[] { "steps", "todos", "tasks", "plan" })
        {
            if (!container.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
                continue;

            int done = 0;
            int total = 0;
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                string title = GetString(item, "title", "content", "activeForm", "description");
                string st = GetString(item, "status").ToLowerInvariant();
                bool doneFlag = GetBool(item, "completed") || st is "done" or "completed" or "skipped";
                total++;
                if (doneFlag)
                    done++;
                else if (st is "in_progress" or "active" && string.IsNullOrWhiteSpace(activeStepTitle))
                    activeStepTitle = title;
                else if (!string.IsNullOrWhiteSpace(title))
                    remainingSteps.Add(title);
            }

            if (total > 0)
            {
                completedSteps = done >= total ? total - 1 : done;
                totalSteps = total;
                return true;
            }
        }

        return false;
    }
}
