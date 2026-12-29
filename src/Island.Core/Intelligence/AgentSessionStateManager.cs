using Island.Core.Models;

namespace Island.Core.Intelligence;

/// <summary>
/// Central authoritative state manager separating application presence, session presence,
/// task execution state, turn boundaries, stale detection, and consistent overview counts.
/// </summary>
public sealed class AgentSessionStateManager
{
    private readonly object _sync = new();
    private readonly Dictionary<string, AgentSession> _sessions = new(StringComparer.Ordinal);
    private IReadOnlyList<AgentProcessPresence> _latestProcesses = Array.Empty<AgentProcessPresence>();

    public object SyncRoot => _sync;

    public static TimeSpan GetStaleTimeout(AgentSession session)
    {
        if (session.State is AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput)
            return TimeSpan.FromMinutes(20);

        // Stopping a reply part-way sends no hook, so quiet reading or thinking is dropped early.
        // The next event brings the session straight back.
        if (session.State is AgentActivityState.ReadingFiles or AgentActivityState.Working)
            return TimeSpan.FromMinutes(2);

        // Long builds, deep code analysis, and large test runs can execute for minutes without emitting hooks.
        if (session.IsProcessAlive)
            return TimeSpan.FromMinutes(10);

        return TimeSpan.FromMinutes(6);
    }

    public IReadOnlyList<AgentProcessPresence> GetRunningProcessesSnapshot()
    {
        lock (_sync)
            return _latestProcesses.ToList();
    }

    public IReadOnlyList<AgentSession> GetSessionsSnapshot()
    {
        lock (_sync)
        {
            return _sessions.Values
                .OrderByDescending(s => s.IsWaiting)
                .ThenByDescending(s => s.IsActivelyWorking)
                .ThenByDescending(s => s.State == AgentActivityState.Failed)
                .ThenByDescending(s => s.HasConfirmedTaskActivity)
                .ThenByDescending(s => s.IsProcessAlive)
                .ThenByDescending(s => s.UpdatedUtc)
                .ToList();
        }
    }

    public AgentSession? GetPrimarySession()
    {
        var now = DateTimeOffset.UtcNow;
        lock (_sync)
        {
            return _sessions.Values
                .OrderByDescending(s => s.State == AgentActivityState.WaitingForApproval)
                .ThenByDescending(s => s.State == AgentActivityState.WaitingForUserInput)
                .ThenByDescending(s => s.IsActivelyWorking)
                .ThenByDescending(s => s.HasCompactBannerActivity(now))
                .ThenByDescending(s => s.State == AgentActivityState.Failed)
                .ThenByDescending(s => s.HasConfirmedTaskActivity)
                .ThenByDescending(s => s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver && s.TabActive && s.State != AgentActivityState.Disconnected)
                .ThenByDescending(s => s.UpdatedUtc)
                .FirstOrDefault();
        }
    }

    public AgentSession? GetSession(string sessionKey)
    {
        lock (_sync)
            return _sessions.TryGetValue(sessionKey, out var s) ? s : null;
    }

    public void RemoveSession(string sessionKey)
    {
        lock (_sync)
            _sessions.Remove(sessionKey);
    }

    public void MarkSessionsUiNotified(IEnumerable<string> sessionKeys)
    {
        lock (_sync)
        {
            foreach (var key in sessionKeys)
            {
                if (_sessions.TryGetValue(key, out var s))
                    s.UiNotified = true;
            }
        }
    }

    public AgentOverviewCounts GetOverviewCounts(AgentKind? filter = null, DateTimeOffset? nowUtc = null)
    {
        lock (_sync)
        {
            var observedAppPids = new HashSet<(AgentKind Provider, int Pid)>();
            foreach (var proc in _latestProcesses)
            {
                if (!filter.HasValue || proc.Provider == filter.Value)
                    observedAppPids.Add((proc.Provider, proc.ProcessId));
            }
            foreach (var s in _sessions.Values)
            {
                if (s.IsProcessAlive && s.ProcessId.HasValue && (!filter.HasValue || s.Agent == filter.Value))
                    observedAppPids.Add((s.Agent, s.ProcessId.Value));
            }

            int working = 0;
            int waiting = 0;
            int completed = 0;

            foreach (var s in _sessions.Values)
            {
                if (filter.HasValue && s.Agent != filter.Value)
                    continue;

                if (s.IsWaiting)
                    waiting++;
                else if (s.IsActivelyWorking)
                    working++;
                else if (s.State == AgentActivityState.Completed)
                    completed++;
            }

            return new AgentOverviewCounts(
                AppsOpenCount: observedAppPids.Count,
                WorkingCount: working,
                WaitingCount: waiting,
                CompletedCount: completed);
        }
    }

    public bool EvaluateStaleSessions(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        bool changed = false;

        lock (_sync)
        {
            foreach (var session in _sessions.Values)
            {
                if (!session.HasConfirmedTaskActivity)
                    continue;

                var anchor = session.LastMeaningfulEventUtc != default
                    ? session.LastMeaningfulEventUtc
                    : session.UpdatedUtc;
                var timeout = GetStaleTimeout(session);
                if (now - anchor <= timeout)
                    continue;

                session.IsStale = true;
                session.State = AgentActivityState.Idle;
                session.CurrentActivity = "Activity stale · Waiting for event";
                session.LastActionLabel = "No recent activity";
                session.LastEventSummary = "No recent hook event received";
                session.EnforceProgressInvariant();
                changed = true;
            }
        }

        return changed;
    }

    internal AgentSession GetOrCreateSessionLocked(
        AgentEvent ev,
        out bool createdNew)
    {
        createdNew = false;

        if (!_sessions.TryGetValue(ev.SessionKey, out var session))
        {
            // If provider fell back to a generic "*-default" SessionId while an active explicit session
            // for the same provider + workspace is already running, attach rather than spawning a duplicate card.
            bool isFallbackId = ev.SessionId.EndsWith("-default", StringComparison.OrdinalIgnoreCase);
            AgentSession? existingForDefault = isFallbackId
                ? _sessions.Values.FirstOrDefault(s =>
                    s.Agent == ev.Agent &&
                    s.HasConfirmedTaskActivity &&
                    (string.IsNullOrWhiteSpace(ev.ProjectName) ||
                     string.IsNullOrWhiteSpace(s.ProjectName) ||
                     s.ProjectName.Equals(ev.ProjectName, StringComparison.OrdinalIgnoreCase)))
                : null;

            if (existingForDefault is not null)
            {
                session = existingForDefault;
            }
            else
            {
                bool isBrowserUi = ev.EventType.StartsWith("browser:", StringComparison.OrdinalIgnoreCase);
                // Attach live matching OS process if already observed via AgentPresenceService
                var matchingProc = _latestProcesses.FirstOrDefault(p => p.Provider == ev.Agent &&
                    (!isBrowserUi || p.InstanceKey.Contains("browser-pid-", StringComparison.OrdinalIgnoreCase)));
                session = new AgentSession
                {
                    SessionKey = ev.SessionKey,
                    Agent = ev.Agent,
                    AgentDisplayName = ev.AgentDisplayName,
                    SessionId = ev.SessionId,
                    StartedUtc = ev.TimestampUtc,
                    TaskStartedUtc = ev.TimestampUtc,
                    LastMeaningfulEventUtc = ev.TimestampUtc,
                    TurnIndex = 1,
                    IsSimulated = ev.IsSimulated,
                    ProcessId = matchingProc?.ProcessId,
                    ParentProcessId = matchingProc?.ParentProcessId,
                    ExecutablePath = matchingProc?.ExecutablePath ?? string.Empty,
                    WindowTitle = matchingProc?.WindowTitle ?? string.Empty,
                    IsProcessAlive = matchingProc is not null,
                    LastObservedProcessUtc = matchingProc?.ObservedUtc,
                    DetectionMethod = ev.IsSimulated
                        ? AgentDetectionMethod.SyntheticDiagnostic
                        : (isBrowserUi
                            ? AgentDetectionMethod.BrowserUiObserver
                            : (matchingProc is not null ? AgentDetectionMethod.HybridConfirmed : AgentDetectionMethod.HookEvents)),
                    Confidence = ev.IsSimulated ? AgentConfidence.SyntheticTest : AgentConfidence.Confirmed
                };
                _sessions[ev.SessionKey] = session;
                createdNew = true;

                if (!ev.IsSimulated && matchingProc is not null)
                    _sessions.Remove(matchingProc.InstanceKey);
            }
        }
        else if (!ev.IsSimulated && session.DetectionMethod == AgentDetectionMethod.ProcessOnly)
        {
            session.DetectionMethod = AgentDetectionMethod.HybridConfirmed;
            session.Confidence = AgentConfidence.Confirmed;
        }

        return session;
    }

    internal static void ArchiveCompletedTurnIfNeeded(
        AgentSession session,
        AgentActivityState nextState,
        DateTimeOffset newTurnStartedUtc,
        AgentHistoryService historyService,
        int retentionDays,
        bool isAnswer = false)
    {
        // A reply that ended with a question finished its turn, so typing the answer starts a new one
        var finishedState = isAnswer ? AgentActivityState.Completed : session.State;
        bool previousTerminal = finishedState is AgentActivityState.Completed
            or AgentActivityState.Failed
            or AgentActivityState.Cancelled;
        bool incomingActive = nextState is AgentActivityState.Initialising
            or AgentActivityState.Working
            or AgentActivityState.ReadingFiles
            or AgentActivityState.EditingFiles
            or AgentActivityState.RunningCommands
            or AgentActivityState.RunningTests
            or AgentActivityState.Composing
            or AgentActivityState.Sending
            or AgentActivityState.Generating
            or AgentActivityState.WaitingForApproval
            or AgentActivityState.WaitingForUserInput;

        if (!previousTerminal || !incomingActive)
            return;

        // Archive finished turn independently before resetting the session's live turn state
        var archive = new AgentSession
        {
            SessionKey = $"{session.SessionKey}#turn-{session.TurnIndex}",
            Agent = session.Agent,
            AgentDisplayName = session.AgentDisplayName,
            SessionId = $"{session.SessionId}#turn-{session.TurnIndex}",
            ProjectName = session.ProjectName,
            WorkingDirectory = session.WorkingDirectory,
            State = finishedState,
            TaskTitle = session.TaskTitle,
            TaskDescription = session.TaskDescription,
            CurrentActivity = session.CurrentActivity,
            LastActionLabel = session.LastActionLabel,
            LastEventSummary = session.LastEventSummary,
            LastErrorMessage = session.LastErrorMessage,
            TestOutcome = session.TestOutcome,
            StartedUtc = session.TaskStartedUtc != default ? session.TaskStartedUtc : session.StartedUtc,
            TaskStartedUtc = session.TaskStartedUtc != default ? session.TaskStartedUtc : session.StartedUtc,
            UpdatedUtc = session.UpdatedUtc,
            EndedUtc = session.EndedUtc ?? session.UpdatedUtc,
            CompletedAtUtc = session.CompletedAtUtc ?? session.EndedUtc ?? session.UpdatedUtc,
            EventCount = session.EventCount,
            IsSimulated = session.IsSimulated,
            DetectionMethod = session.DetectionMethod,
            Confidence = session.Confidence,
            ProgressPercent = finishedState == AgentActivityState.Completed && session.DetectionMethod != AgentDetectionMethod.BrowserUiObserver
                ? 100.0
                : null
        };
        archive.RecentEvents.AddRange(session.RecentEvents.TakeLast(12));
        historyService.RecordOrUpdateSession(archive, retentionDays);

        AgentActivityAggregator.BeginNewTaskTurn(session, newTurnStartedUtc);
    }

    internal bool SyncProcessPresenceInternal(
        IReadOnlyList<AgentProcessPresence> runningProcesses,
        AgentHistoryService historyService,
        int retentionDays,
        DateTimeOffset now,
        out List<AgentSession> updatedToNotify)
    {
        bool changed = false;
        var observedPids = new HashSet<int>(runningProcesses.Select(p => p.ProcessId));
        updatedToNotify = new List<AgentSession>();

        lock (_sync)
        {
            _latestProcesses = runningProcesses.ToList();

            // 1. Update / attach live OS processes without overwriting confirmed Completed/Failed task states
            foreach (var proc in runningProcesses)
            {
                bool isBrowserProc = proc.InstanceKey.Contains("browser-pid-", StringComparison.OrdinalIgnoreCase);

                // Avoid duplicating a browser ChatGPT tab placeholder once live BrowserUiObserver telemetry is present for that browser/tab
                if (isBrowserProc && proc.Provider == AgentKind.ChatGPT)
                {
                    var matchingBrowserSession = _sessions.Values.FirstOrDefault(s =>
                        s.Agent == AgentKind.ChatGPT &&
                        s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver &&
                        !s.IsStale &&
                        s.State != AgentActivityState.Disconnected &&
                        (s.ProcessId == proc.ProcessId ||
                         string.IsNullOrWhiteSpace(s.ProjectName) ||
                         string.IsNullOrWhiteSpace(proc.ProjectName) ||
                         s.ProjectName.Contains(proc.ProjectName, StringComparison.OrdinalIgnoreCase) ||
                         proc.ProjectName.Contains(s.ProjectName, StringComparison.OrdinalIgnoreCase)));

                    if (matchingBrowserSession is not null)
                    {
                        matchingBrowserSession.ProcessId ??= proc.ProcessId;
                        matchingBrowserSession.ParentProcessId ??= proc.ParentProcessId;
                        if (string.IsNullOrWhiteSpace(matchingBrowserSession.ExecutablePath))
                            matchingBrowserSession.ExecutablePath = proc.ExecutablePath;
                        matchingBrowserSession.IsProcessAlive = true;
                        matchingBrowserSession.LastObservedProcessUtc = now;
                        if (_sessions.Remove(proc.InstanceKey))
                            changed = true;
                        continue;
                    }
                }

                var matchingHookSession = _sessions.Values.FirstOrDefault(s =>
                    s.Agent == proc.Provider &&
                    s.DetectionMethod != AgentDetectionMethod.ProcessOnly &&
                    s.DetectionMethod != AgentDetectionMethod.SyntheticDiagnostic &&
                    s.DetectionMethod != AgentDetectionMethod.BrowserUiObserver &&
                    (s.ProcessId == proc.ProcessId ||
                     (s.ProcessId == null && s.IsActive && !proc.IsDesktopHostOnly &&
                      (string.IsNullOrWhiteSpace(proc.ProjectName) ||
                       string.IsNullOrWhiteSpace(s.ProjectName) ||
                       s.ProjectName.Contains(proc.ProjectName, StringComparison.OrdinalIgnoreCase) ||
                       proc.ProjectName.Contains(s.ProjectName, StringComparison.OrdinalIgnoreCase) ||
                       s.ProjectName == "Workspace"))));

                if (matchingHookSession is not null)
                {
                    if (matchingHookSession.ProcessId != proc.ProcessId ||
                        matchingHookSession.DetectionMethod != AgentDetectionMethod.HybridConfirmed ||
                        !matchingHookSession.IsProcessAlive)
                    {
                        matchingHookSession.ProcessId = proc.ProcessId;
                        matchingHookSession.ParentProcessId = proc.ParentProcessId;
                        matchingHookSession.ExecutablePath = proc.ExecutablePath;
                        matchingHookSession.WindowTitle = proc.WindowTitle;
                        matchingHookSession.IsProcessAlive = true;
                        matchingHookSession.DetectionMethod = AgentDetectionMethod.HybridConfirmed;
                        matchingHookSession.Confidence = AgentConfidence.Confirmed;
                        changed = true;
                    }
                    matchingHookSession.LastObservedProcessUtc = now;

                    if (_sessions.Remove(proc.InstanceKey))
                        changed = true;
                    continue;
                }

                if (!_sessions.TryGetValue(proc.InstanceKey, out var procSession))
                {
                    procSession = new AgentSession
                    {
                        SessionKey = proc.InstanceKey,
                        Agent = proc.Provider,
                        AgentDisplayName = proc.ProviderDisplayName,
                        SessionId = $"pid-{proc.ProcessId}",
                        ProjectName = proc.ProjectName,
                        WorkingDirectory = proc.WorkspacePath,
                        State = proc.IsDesktopHostOnly ? AgentActivityState.Unknown : AgentActivityState.Discovered,
                        TaskDescription = "Activity unavailable",
                        CurrentActivity = proc.IsDesktopHostOnly ? "App open" : "Activity unavailable",
                        LastActionLabel = "Activity unavailable",
                        LastEventSummary = proc.IsDesktopHostOnly
                            ? "App open"
                            : "Application running · Activity unknown",
                        ApprovalStatus = "Unavailable",
                        StartedUtc = proc.StartedUtc,
                        TaskStartedUtc = proc.StartedUtc,
                        UpdatedUtc = now,
                        LastMeaningfulEventUtc = now,
                        ProcessId = proc.ProcessId,
                        ParentProcessId = proc.ParentProcessId,
                        ExecutablePath = proc.ExecutablePath,
                        WindowTitle = proc.WindowTitle,
                        LastObservedProcessUtc = now,
                        IsProcessAlive = true,
                        IsObserved = true,
                        DetectionMethod = AgentDetectionMethod.ProcessOnly,
                        Confidence = AgentConfidence.ProcessOnly
                    };
                    _sessions[proc.InstanceKey] = procSession;
                    updatedToNotify.Add(procSession);
                    changed = true;
                }
                else
                {
                    if (!procSession.IsProcessAlive ||
                        procSession.State is AgentActivityState.Disconnected or AgentActivityState.Idle)
                    {
                        procSession.State = proc.IsDesktopHostOnly ? AgentActivityState.Unknown : AgentActivityState.Discovered;
                        procSession.EndedUtc = null;
                        procSession.IsProcessAlive = true;
                        changed = true;
                    }
                    if (!string.IsNullOrWhiteSpace(proc.ProjectName) && procSession.ProjectName != proc.ProjectName)
                    {
                        procSession.ProjectName = proc.ProjectName;
                        changed = true;
                    }
                    if (!string.IsNullOrWhiteSpace(proc.WindowTitle))
                        procSession.WindowTitle = proc.WindowTitle;
                    procSession.LastObservedProcessUtc = now;
                    procSession.UpdatedUtc = now;
                }
            }

            // 2. Detect closed processes cleanly without leaving phantom active tasks
            // Note: BrowserUiObserver sessions depend on browser pagehide/extension stale timeouts, NOT active MainWindowTitle!
            // Switching Chrome tabs from chatgpt.com to YouTube removes browser-pid from MainWindowTitle even while ChatGPT still generates.
            foreach (var session in _sessions.Values)
            {
                if (session.DetectionMethod == AgentDetectionMethod.BrowserUiObserver)
                    continue;

                if (session.ProcessId.HasValue &&
                    session.IsProcessAlive &&
                    !observedPids.Contains(session.ProcessId.Value))
                {
                    session.IsProcessAlive = false;
                    if (session.DetectionMethod == AgentDetectionMethod.ProcessOnly || session.IsActive)
                    {
                        session.State = AgentActivityState.Disconnected;
                        session.IsStale = false;
                        session.EndedUtc = now;
                        session.UpdatedUtc = now;
                        session.CurrentActivity = "Application closed";
                        session.LastActionLabel = "Application closed";
                        session.LastEventSummary = "Process exited cleanly";
                        session.EnforceProgressInvariant();
                        if (session.DetectionMethod != AgentDetectionMethod.ProcessOnly)
                            historyService.RecordOrUpdateSession(session, retentionDays);
                        updatedToNotify.Add(session);
                        changed = true;
                    }
                }
            }
        }

        return changed;
    }

    internal void TrimBoundedSessionsLocked(AgentSession keepSession)
    {
        if (_sessions.Count <= 24)
            return;

        var oldestInactive = _sessions.Values
            .Where(s => !s.IsActive && s.SessionKey != keepSession.SessionKey)
            .OrderBy(s => s.UpdatedUtc)
            .FirstOrDefault();
        if (oldestInactive is not null)
            _sessions.Remove(oldestInactive.SessionKey);
    }

    internal bool ContainsSessionLocked(string sessionKey) => _sessions.ContainsKey(sessionKey);
}
