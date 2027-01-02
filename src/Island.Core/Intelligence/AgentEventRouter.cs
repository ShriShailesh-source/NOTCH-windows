using Island.Core.Models;

namespace Island.Core.Intelligence;

public sealed class AgentEventRouter
{
    public sealed record ProviderRoutingDiagnostics(
        long RealEventsRouted,
        long SyntheticEventsRouted,
        long DroppedCount,
        string LastError);

    private readonly IReadOnlyList<IAgentAdapter> _adapters;
    private readonly AgentHistoryService _historyService;
    private readonly AgentSessionStateManager _stateManager = new();
    private readonly Dictionary<string, (string Signature, DateTimeOffset Timestamp)> _recentEventHashes = new();
    private readonly Dictionary<string, DateTimeOffset> _notificationGroupCooldowns = new();
    private readonly Dictionary<AgentKind, (long Real, long Synthetic, long Dropped, string Err)> _routingStats = new();

    public AgentSessionStateManager StateManager => _stateManager;

    public AgentEventRouter(AgentHistoryService historyService, IEnumerable<IAgentAdapter>? adapters = null)
    {
        _historyService = historyService;
        _adapters = adapters?.ToList() ?? new List<IAgentAdapter>
        {
            new ClaudeCodeAdapter(),
            new CodexAdapter(),
            new AntigravityAdapter(),
            new ChatGPTAdapter(),
            new GenericAgentAdapter()
        };
    }

    public event EventHandler<AgentSession>? SessionUpdated;
    public event EventHandler<AgentNotification>? NotificationReady;
    public event EventHandler<(AgentKind Provider, DateTimeOffset TimestampUtc)>? ProviderVerified;
    public event EventHandler<(AgentKind Provider, DateTimeOffset TimestampUtc)>? RealEventVerified;
    public event EventHandler<(AgentKind Provider, DateTimeOffset TimestampUtc)>? PingVerified;
    public event EventHandler? PresenceSynchronized;

    public ProviderRoutingDiagnostics GetProviderRoutingDiagnostics(AgentKind kind)
    {
        lock (_stateManager.SyncRoot)
        {
            return _routingStats.TryGetValue(kind, out var s)
                ? new ProviderRoutingDiagnostics(s.Real, s.Synthetic, s.Dropped, s.Err)
                : new ProviderRoutingDiagnostics(0, 0, 0, string.Empty);
        }
    }

    public AgentOverviewCounts GetOverviewCounts(AgentKind? filter = null, DateTimeOffset? nowUtc = null)
        => _stateManager.GetOverviewCounts(filter, nowUtc);

    public bool EvaluateStaleSessions(DateTimeOffset? nowUtc = null)
    {
        bool changed = _stateManager.EvaluateStaleSessions(nowUtc);
        if (changed)
            PresenceSynchronized?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public IReadOnlyList<AgentProcessPresence> GetRunningProcessesSnapshot()
        => _stateManager.GetRunningProcessesSnapshot();

    public void MarkSessionsUiNotified(IEnumerable<string> sessionKeys)
        => _stateManager.MarkSessionsUiNotified(sessionKeys);

    public bool SyncProcessPresence(IReadOnlyList<AgentProcessPresence> runningProcesses, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        bool changed = _stateManager.SyncProcessPresenceInternal(
            runningProcesses,
            _historyService,
            retentionDays: 14,
            now,
            out var updatedToNotify);

        if (changed)
        {
            foreach (var s in updatedToNotify)
                SessionUpdated?.Invoke(this, s);
            PresenceSynchronized?.Invoke(this, EventArgs.Empty);
        }
        return changed;
    }

    public IReadOnlyList<AgentSession> GetSessionsSnapshot()
        => _stateManager.GetSessionsSnapshot();

    public AgentSession? GetPrimarySession()
        => _stateManager.GetPrimarySession();

    public AgentSession? GetSession(string sessionKey)
        => _stateManager.GetSession(sessionKey);

    /// <summary>Whether agent activity is saved to disk. Live status works either way.</summary>
    public bool HistoryEnabled
    {
        get => _historyService.Enabled;
        set => _historyService.Enabled = value;
    }

    public IReadOnlyList<AgentEvent> GetTimelineSnapshot(AgentKind? provider = null, string? projectFilter = null, int limit = 60)
        => _historyService.QueryTimeline(provider, projectFilter, limit);

    public IReadOnlyList<AgentHistoryEntry> GetHistorySnapshot(AgentKind? provider = null, string? projectFilter = null)
        => _historyService.Query(provider, projectFilter);

    public IReadOnlyList<AgentAction> GetActionsForSession(AgentSession session)
    {
        var adapter = _adapters.FirstOrDefault(a => a.AgentKind == session.Agent)
            ?? _adapters[^1];
        return adapter.GetSupportedActions(session);
    }

    public AgentEvent? Ingest(RawAgentBridgeEnvelope envelope, AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!settings.AgentIntelligenceEnabled)
            return null;

        var adapter = _adapters.FirstOrDefault(a => a.CanHandle(envelope));
        if (adapter is null)
            return null;

        if (envelope.IsDiagnosticPing || string.Equals(envelope.HookEvent, "__diagnostic_ping", StringComparison.OrdinalIgnoreCase))
        {
            if (!envelope.IsSimulated)
            {
                ProviderVerified?.Invoke(this, (adapter.AgentKind, envelope.ReceivedUtc));
                PingVerified?.Invoke(this, (adapter.AgentKind, envelope.ReceivedUtc));
            }
            return null;
        }

        bool isSyntheticDiag = envelope.IsSimulated ||
                               string.Equals(envelope.HookEvent, "__synthetic_diag", StringComparison.OrdinalIgnoreCase);

        if (!settings.IsProviderEnabled(adapter.AgentKind))
        {
            lock (_stateManager.SyncRoot)
            {
                _routingStats.TryGetValue(adapter.AgentKind, out var st);
                _routingStats[adapter.AgentKind] = (st.Real, st.Synthetic, st.Dropped + 1, "Provider monitoring disabled in Settings");
            }
            return null;
        }

        var ev = adapter.Normalize(envelope);
        if (ev is null)
        {
            lock (_stateManager.SyncRoot)
            {
                _routingStats.TryGetValue(adapter.AgentKind, out var st);
                _routingStats[adapter.AgentKind] = (st.Real, st.Synthetic, st.Dropped + 1, "Adapter returned null (malformed JSON payload)");
            }
            return null;
        }

        if (isSyntheticDiag && !ev.IsSimulated)
            ev = ev with { IsSimulated = true };

        AgentSession updatedSession;
        AgentNotification? notif = null;

        lock (_stateManager.SyncRoot)
        {
            // Deduplicate ONLY explicit Desktop ChatGPT->Codex links; never suppress isolated Browser UI ChatGPT events.
            if (ev.Agent == AgentKind.ChatGPT &&
                !ev.EventType.StartsWith("browser:", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(ev.LinkedSessionId) &&
                _stateManager.ContainsSessionLocked($"{AgentKind.OpenAICodex}:{ev.LinkedSessionId}"))
            {
                return null;
            }

            // Claude Code reports "idle" about a minute after finishing or asking; neither is news
            if (ev.IsIdleReminder &&
                _stateManager.GetSession(ev.SessionKey)?.State is AgentActivityState.Completed
                    or AgentActivityState.Failed
                    or AgentActivityState.Cancelled
                    or AgentActivityState.Disconnected
                    or AgentActivityState.WaitingForApproval
                    or AgentActivityState.WaitingForUserInput)
            {
                return null;
            }

            // The permission reminder that follows a multiple-choice question is about that same question
            if (ev.State == AgentActivityState.WaitingForApproval &&
                ev.EventType.Equals("Notification", StringComparison.OrdinalIgnoreCase) &&
                _stateManager.GetSession(ev.SessionKey) is { State: AgentActivityState.WaitingForUserInput, LastToolName: "AskUserQuestion" })
            {
                return null;
            }

            // Deduplicate identical consecutive events within 400ms
            string sig = $"{ev.SessionKey}|{ev.EventType}|{ev.State}|{ev.ToolName}|{ev.FilePath}|{ev.CommandLine}|{ev.TaskSummary}";
            if (_recentEventHashes.TryGetValue(ev.SessionKey, out var prev) &&
                string.Equals(prev.Signature, sig, StringComparison.Ordinal) &&
                (ev.TimestampUtc - prev.Timestamp).TotalMilliseconds < 400)
            {
                return null;
            }
            _recentEventHashes[ev.SessionKey] = (sig, ev.TimestampUtc);

            var session = _stateManager.GetOrCreateSessionLocked(ev, out _);

            _routingStats.TryGetValue(ev.Agent, out var rStats);
            _routingStats[ev.Agent] = ev.IsSimulated
                ? (rStats.Real, rStats.Synthetic + 1, rStats.Dropped, string.Empty)
                : (rStats.Real + 1, rStats.Synthetic, rStats.Dropped, string.Empty);

            var previousState = session.State;
            // Enforce monotonic timestamps
            var ts = ev.TimestampUtc >= session.UpdatedUtc ? ev.TimestampUtc : session.UpdatedUtc;

            // Archive completed/failed turn cleanly before opening a new active turn on the same conversationId
            AgentSessionStateManager.ArchiveCompletedTurnIfNeeded(
                session,
                ev.State,
                ts,
                _historyService,
                settings.AgentHistoryRetentionDays,
                isAnswer: previousState == AgentActivityState.WaitingForUserInput &&
                          ev.EventType.Equals("UserPromptSubmit", StringComparison.OrdinalIgnoreCase));

            session.IsStale = false;
            session.ProjectName = string.IsNullOrWhiteSpace(ev.ProjectName) ? session.ProjectName : ev.ProjectName;
            if (!string.IsNullOrWhiteSpace(ev.WorkingDirectory))
                session.WorkingDirectory = ev.WorkingDirectory;
            if (!string.IsNullOrWhiteSpace(ev.ModelName))
                session.ModelName = ev.ModelName;
            if (ev.TabActive.HasValue)
                session.TabActive = ev.TabActive.Value;
            if (!string.IsNullOrWhiteSpace(ev.ConversationKey))
                session.ConversationKey = ev.ConversationKey;
            session.IsObserved = ev.IsObserved;
            if (envelope.HostProcesses is { Count: > 0 })
                session.HostProcesses = envelope.HostProcesses;

            NoteQuestionLocked(session.SessionKey, ev, envelope);

            session.State = ev.State;
            session.CurrentActivity = session.CompactStatusText;
            session.UpdatedUtc = ts;
            session.LastMeaningfulEventUtc = ts;
            session.EventCount++;
            session.IsSimulated = session.IsSimulated || ev.IsSimulated;

            if (!string.IsNullOrWhiteSpace(ev.ToolName))
                session.LastToolName = ev.ToolName;
            if (!string.IsNullOrWhiteSpace(ev.FilePath))
            {
                session.ActiveFilePath = ev.FilePath;
                if (ev.State == AgentActivityState.ReadingFiles &&
                    !session.ReadFiles.Contains(ev.FilePath, StringComparer.OrdinalIgnoreCase))
                {
                    session.ReadFiles.Add(ev.FilePath);
                    if (session.ReadFiles.Count > 25)
                        session.ReadFiles.RemoveAt(0);
                }
                else if (ev.State == AgentActivityState.EditingFiles &&
                    !session.ChangedFiles.Contains(ev.FilePath, StringComparer.OrdinalIgnoreCase))
                {
                    session.ChangedFiles.Add(ev.FilePath);
                    if (session.ChangedFiles.Count > 25)
                        session.ChangedFiles.RemoveAt(0);
                }
            }
            if (!string.IsNullOrWhiteSpace(ev.CommandLine))
            {
                session.LastCommand = ev.CommandLine;
                if (session.RecentCommands.Count == 0 ||
                    !string.Equals(session.RecentCommands[^1], ev.CommandLine, StringComparison.Ordinal))
                {
                    session.RecentCommands.Add(ev.CommandLine);
                    if (session.RecentCommands.Count > 15)
                        session.RecentCommands.RemoveAt(0);
                }
            }
            if (!string.IsNullOrWhiteSpace(ev.TaskSummary))
            {
                session.LastEventSummary = ev.TaskSummary;
                if (string.IsNullOrWhiteSpace(session.TaskDescription) || ev.State is AgentActivityState.Working or AgentActivityState.Initialising)
                    session.TaskDescription = ev.TaskSummary;
            }
            if (!string.IsNullOrWhiteSpace(ev.ErrorMessage))
                session.LastErrorMessage = ev.ErrorMessage;
            if (!string.IsNullOrWhiteSpace(ev.TestOutcome))
                session.TestOutcome = ev.TestOutcome;

            session.ApprovalStatus = ev.State switch
            {
                AgentActivityState.WaitingForApproval => "Approval required",
                AgentActivityState.WaitingForUserInput => "Input required",
                _ => "Clear"
            };

            if (ev.State is AgentActivityState.Completed or AgentActivityState.Failed or AgentActivityState.Cancelled or AgentActivityState.Disconnected)
            {
                session.EndedUtc = ts;
            }
            else
            {
                session.EndedUtc = null;
            }

            session.RecentEvents.Add(ev);
            if (session.RecentEvents.Count > 40)
                session.RecentEvents.RemoveAt(0);

            bool isMeaningfulForFeed = AgentActivityAggregator.ApplyAggregatedEvent(session, ev, previousState);
            session.EnforceProgressInvariant();

            _stateManager.TrimBoundedSessionsLocked(session);

            _historyService.RecordOrUpdateSession(session, settings.AgentHistoryRetentionDays);
            if (isMeaningfulForFeed)
                _historyService.RecordTimelineEvent(ev, settings.AgentHistoryRetentionDays);
            notif = EvaluateNotificationLocked(session, ev, previousState, settings);
            updatedSession = session;
        }

        if (!ev.IsSimulated)
        {
            ProviderVerified?.Invoke(this, (ev.Agent, ev.TimestampUtc));
            RealEventVerified?.Invoke(this, (ev.Agent, ev.TimestampUtc));
        }

        SessionUpdated?.Invoke(this, updatedSession);
        if (notif is not null)
            NotificationReady?.Invoke(this, notif);

        return ev;
    }

    private readonly Dictionary<string, List<AgentQuestion>> _questions = new(); // newest last

    /// <summary>What a session would like to do and can hear about from ISLAND, newest first.</summary>
    public AgentQuestion? OpenQuestion(string? sessionKey)
    {
        lock (_stateManager.SyncRoot)
            return _questions.GetValueOrDefault(sessionKey ?? string.Empty)?.LastOrDefault(q => q.IsOpen);
    }

    /// <summary>False when it was already settled, for example in the agent's own window.</summary>
    public bool AnswerQuestion(string sessionKey, AgentQuestion question, bool allow)
    {
        if (!question.Reply(allow))
            return false;
        lock (_stateManager.SyncRoot)
        {
            if (_stateManager.GetSession(sessionKey) is { State: AgentActivityState.WaitingForApproval } session && OpenQuestion(sessionKey) is null)
            {
                session.State = AgentActivityState.Working;
                session.ApprovalStatus = "Clear";
                session.LastEventSummary = allow ? "You allowed it" : "You denied it";
                session.CurrentActivity = session.CompactStatusText;
                session.UpdatedUtc = DateTimeOffset.UtcNow;
                session.LastMeaningfulEventUtc = session.UpdatedUtc;
            }
        }
        RaiseUpdated(sessionKey);
        return true;
    }

    // Whatever an agent does next means its earlier question was answered in its own window. Reminders are not something it does
    private void NoteQuestionLocked(string sessionKey, AgentEvent ev, RawAgentBridgeEnvelope envelope)
    {
        if (_questions.TryGetValue(sessionKey, out var open) && !ev.EventType.Equals("Notification", StringComparison.OrdinalIgnoreCase))
        {
            string asker = AgentJsonHelper.AgentIdOf(envelope.PayloadJson);
            bool all = ev.EventType is "Stop" or "UserPromptSubmit" or "SessionStart" or "SessionEnd";
            foreach (var q in open.Where(q => all || q.Asker == asker).ToList())
                q.Withdraw();
        }
        if (envelope.Question is not { IsOpen: true } question)
            return;
        if (!_questions.TryGetValue(sessionKey, out open)) // the last one leaving took the list with it
            _questions[sessionKey] = open = new();
        open.Add(question);
        question.Closed += (_, _) =>
        {
            lock (_stateManager.SyncRoot)
            {
                open.Remove(question);
                if (open.Count == 0 && _questions.GetValueOrDefault(sessionKey) == open)
                    _questions.Remove(sessionKey);
            }
            Task.Run(() => RaiseUpdated(sessionKey));
        };
    }

    private void RaiseUpdated(string sessionKey)
    {
        if (_stateManager.GetSession(sessionKey) is { } session)
            SessionUpdated?.Invoke(this, session);
    }

    public void RemoveSession(string sessionKey)
        => _stateManager.RemoveSession(sessionKey);

    public IReadOnlyList<AgentAttentionItem> GetAttentionQueue(
        AgentKind? providerFilter = null,
        string? projectFilter = null)
    {
        var sessions = GetSessionsSnapshot();
        var items = new List<AgentAttentionItem>();

        foreach (var s in sessions)
        {
            if (providerFilter.HasValue && s.Agent != providerFilter.Value)
                continue;
            if (!string.IsNullOrWhiteSpace(projectFilter) &&
                !s.ProjectName.Contains(projectFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (s.State == AgentActivityState.WaitingForApproval)
            {
                items.Add(new AgentAttentionItem
                {
                    ItemId = $"attn:{s.SessionKey}:approval",
                    SessionKey = s.SessionKey,
                    Provider = s.Agent,
                    AgentName = s.AgentDisplayName,
                    ProjectName = s.ProjectName,
                    ProjectDirectory = s.WorkingDirectory,
                    Category = "Permission",
                    Title = $"{s.AgentDisplayName} needs approval",
                    Detail = string.IsNullOrWhiteSpace(s.CurrentActivity) ? s.TaskDescription : s.CurrentActivity,
                    Priority = 100,
                    RelevantFilePath = string.IsNullOrWhiteSpace(s.ActiveFilePath) ? null : s.ActiveFilePath,
                    TimestampUtc = s.UpdatedUtc
                });
            }
            else if (s.State == AgentActivityState.WaitingForUserInput)
            {
                items.Add(new AgentAttentionItem
                {
                    ItemId = $"attn:{s.SessionKey}:input",
                    SessionKey = s.SessionKey,
                    Provider = s.Agent,
                    AgentName = s.AgentDisplayName,
                    ProjectName = s.ProjectName,
                    ProjectDirectory = s.WorkingDirectory,
                    Category = "Input Required",
                    Title = $"{s.AgentDisplayName} waiting for input",
                    Detail = string.IsNullOrWhiteSpace(s.CurrentActivity) ? s.TaskDescription : s.CurrentActivity,
                    Priority = 90,
                    RelevantFilePath = string.IsNullOrWhiteSpace(s.ActiveFilePath) ? null : s.ActiveFilePath,
                    TimestampUtc = s.UpdatedUtc
                });
            }
            else if (s.State == AgentActivityState.Failed || !string.IsNullOrWhiteSpace(s.LastErrorMessage))
            {
                items.Add(new AgentAttentionItem
                {
                    ItemId = $"attn:{s.SessionKey}:error",
                    SessionKey = s.SessionKey,
                    Provider = s.Agent,
                    AgentName = s.AgentDisplayName,
                    ProjectName = s.ProjectName,
                    ProjectDirectory = s.WorkingDirectory,
                    Category = "Error",
                    Title = $"{s.AgentDisplayName} error · {s.ProjectName}",
                    Detail = !string.IsNullOrWhiteSpace(s.LastErrorMessage) ? s.LastErrorMessage : s.LastEventSummary,
                    Priority = 85,
                    RelevantFilePath = string.IsNullOrWhiteSpace(s.ActiveFilePath) ? null : s.ActiveFilePath,
                    TimestampUtc = s.UpdatedUtc
                });
            }
            else if (s.TestOutcome.StartsWith("Fail", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new AgentAttentionItem
                {
                    ItemId = $"attn:{s.SessionKey}:tests",
                    SessionKey = s.SessionKey,
                    Provider = s.Agent,
                    AgentName = s.AgentDisplayName,
                    ProjectName = s.ProjectName,
                    ProjectDirectory = s.WorkingDirectory,
                    Category = "Failed Tests",
                    Title = $"Tests failed · {s.ProjectName}",
                    Detail = s.TestOutcome,
                    Priority = 80,
                    RelevantFilePath = string.IsNullOrWhiteSpace(s.ActiveFilePath) ? null : s.ActiveFilePath,
                    TimestampUtc = s.UpdatedUtc
                });
            }
            else if (s.State == AgentActivityState.Completed &&
                     (DateTimeOffset.UtcNow - s.UpdatedUtc) <= TimeSpan.FromMinutes(30))
            {
                items.Add(new AgentAttentionItem
                {
                    ItemId = $"attn:{s.SessionKey}:completed",
                    SessionKey = s.SessionKey,
                    Provider = s.Agent,
                    AgentName = s.AgentDisplayName,
                    ProjectName = s.ProjectName,
                    ProjectDirectory = s.WorkingDirectory,
                    Category = "Completed",
                    Title = $"{s.AgentDisplayName} completed · {s.ProjectName}",
                    Detail = string.IsNullOrWhiteSpace(s.LastEventSummary) ? $"Finished in {s.FormattedElapsed}" : s.LastEventSummary,
                    Priority = 30,
                    RelevantFilePath = string.IsNullOrWhiteSpace(s.ActiveFilePath) ? null : s.ActiveFilePath,
                    TimestampUtc = s.UpdatedUtc
                });
            }
        }

        return items
            .OrderByDescending(i => i.Priority)
            .ThenByDescending(i => i.TimestampUtc)
            .ToList();
    }

    public IReadOnlyList<AgentProjectGroup> GetProjectGroups(
        IReadOnlyList<AgentCollisionWarning>? collisions = null)
    {
        var sessions = GetSessionsSnapshot();
        var activeCollisions = collisions ?? Array.Empty<AgentCollisionWarning>();

        return sessions
            .GroupBy(
                s => !string.IsNullOrWhiteSpace(s.WorkingDirectory)
                    ? s.WorkingDirectory.TrimEnd('\\', '/')
                    : (string.IsNullOrWhiteSpace(s.ProjectName) ? "General" : s.ProjectName),
                StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var list = g.OrderByDescending(x => x.IsActive).ThenByDescending(x => x.UpdatedUtc).ToList();
                var lead = list[0];
                var files = list
                    .SelectMany(x => x.ChangedFiles.Concat(
                        string.IsNullOrWhiteSpace(x.ActiveFilePath) ? Array.Empty<string>() : new[] { x.ActiveFilePath }))
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(8)
                    .ToList();
                bool hasCollision = activeCollisions.Any(c =>
                    (!string.IsNullOrWhiteSpace(lead.WorkingDirectory) &&
                     string.Equals(c.ProjectDirectory.TrimEnd('\\', '/'), lead.WorkingDirectory.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    || string.Equals(c.ProjectName, lead.ProjectName, StringComparison.OrdinalIgnoreCase));

                int activeCount = list.Count(s => s.HasConfirmedTaskActivity);
                int attnCount = list.Count(s => s.NeedsAttention);

                return new AgentProjectGroup
                {
                    ProjectName = string.IsNullOrWhiteSpace(lead.ProjectName) ? "Workspace" : lead.ProjectName,
                    ProjectDirectory = lead.WorkingDirectory,
                    ActiveCount = activeCount,
                    AttentionCount = attnCount,
                    Sessions = list,
                    ActiveFiles = files,
                    HasCollisionWarning = hasCollision,
                    SummaryLine = activeCount > 0
                        ? $"{activeCount} active · {string.Join(", ", list.Select(s => s.AgentDisplayName).Distinct())}"
                        : $"{list.Count} recent · {lead.CompactStatusText}"
                };
            })
            .OrderByDescending(g => g.HasCollisionWarning)
            .ThenByDescending(g => g.AttentionCount)
            .ThenByDescending(g => g.ActiveCount)
            .ToList();
    }

    private AgentNotification? EvaluateNotificationLocked(
        AgentSession session,
        AgentEvent ev,
        AgentActivityState previousState,
        AppSettings settings)
    {
        if (!settings.NotificationsEnabled || !settings.AgentIntelligenceEnabled || !settings.IsProviderNotificationEnabled(session.Agent))
            return null;

        bool shouldEmit = false;
        bool highPriority = false;
        string title = $"{session.AgentDisplayName} · {session.ProjectName}";
        string subtitle = ev.TaskSummary;

        if (ev.State is AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput)
        {
            shouldEmit = settings.AgentNotifyOnApproval;
            highPriority = true;
            title = ev.State == AgentActivityState.WaitingForApproval
                ? $"{session.AgentDisplayName} Needs Approval"
                : $"{session.AgentDisplayName} Needs Input";
            subtitle = $"{session.ProjectName} · {ev.TaskSummary}";
        }
        else if (ev.State == AgentActivityState.Failed)
        {
            shouldEmit = settings.AgentNotifyOnCompletion;
            highPriority = true;
            title = $"{session.AgentDisplayName} Encountered an Error";
            subtitle = !string.IsNullOrWhiteSpace(ev.ErrorMessage) ? ev.ErrorMessage : $"{session.ProjectName} · {ev.TaskSummary}";
        }
        else if (ev.State == AgentActivityState.Completed)
        {
            shouldEmit = settings.AgentNotifyOnCompletion;
            title = $"{session.AgentDisplayName} Completed";
            subtitle = $"{session.ProjectName} · {session.FormattedElapsed}";
        }
        else if (!string.IsNullOrWhiteSpace(ev.TestOutcome))
        {
            shouldEmit = settings.AgentNotifyOnTests;
            highPriority = ev.TestOutcome.StartsWith("Failed", StringComparison.OrdinalIgnoreCase);
            title = $"Tests {ev.TestOutcome} · {session.ProjectName}";
            subtitle = session.AgentDisplayName;
        }
        else if (ev.State == AgentActivityState.EditingFiles)
        {
            shouldEmit = settings.AgentNotifyOnFileEdit;
            title = $"{session.AgentDisplayName} Editing";
            subtitle = string.IsNullOrWhiteSpace(ev.FilePath)
                ? session.ProjectName
                : $"{Path.GetFileName(ev.FilePath)} · {session.ProjectName}";
        }
        else if (ev.State == AgentActivityState.Initialising ||
                 (previousState == AgentActivityState.Completed && ev.State == AgentActivityState.Working))
        {
            shouldEmit = settings.AgentNotifyOnStart;
            title = $"{session.AgentDisplayName} Working";
            subtitle = session.ProjectName;
        }

        if (!shouldEmit)
            return null;

        // Group repetitive tool events within an 8-second window (never throttle high-priority approval/error/completion!)
        string groupKey = $"{session.SessionKey}:{ev.State}";
        if (!highPriority && ev.State != AgentActivityState.Completed)
        {
            if (_notificationGroupCooldowns.TryGetValue(groupKey, out var lastSent) &&
                (ev.TimestampUtc - lastSent).TotalSeconds < 8.0)
            {
                return null;
            }
        }
        _notificationGroupCooldowns[groupKey] = ev.TimestampUtc;

        return new AgentNotification(
            GroupKey: groupKey,
            Agent: session.Agent,
            SessionKey: session.SessionKey,
            Title: title,
            Subtitle: subtitle,
            State: ev.State,
            IsHighPriority: highPriority,
            CreatedUtc: ev.TimestampUtc);
    }
}
