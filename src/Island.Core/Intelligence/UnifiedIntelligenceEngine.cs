using Island.Core.Adaptive;
using Island.Core.Companion;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.SystemControl;
using Island.Core.Utilities;

namespace Island.Core.Intelligence;

/// <summary>
/// Central coordinator uniting Desktop Activity Radar, AI Agent Mission Control 2.0,
/// Adaptive Context Engine, Hardware Performance Advisor, Privacy-First Smart Clipboard,
/// Desktop Memory Journal, and Quick Command Centre without duplicating state or blocking UI.
/// </summary>
public sealed class UnifiedIntelligenceEngine : IDisposable
{
    private readonly AgentEventRouter _agentRouter;
    private readonly DesktopActivityRadarService _radar;
    private readonly DownloadActivityService _downloads;
    private readonly AdaptiveContextService _context;
    private readonly AgentCollisionDetector _collisionDetector;
    private readonly DesktopMemoryService _memory;
    private readonly ClipboardIntelligenceService _clipboard;
    private readonly PerformanceAdvisor _performanceAdvisor;
    private readonly QuickCommandService _quickCommand;
    private readonly Island.Core.Modules.ModuleRegistryService _modules;
    private readonly Island.Core.Activity.UnifiedActivityEngine _unifiedActivity;
    private readonly DailyCompanionService _companion;
    private readonly WeatherService _weather;
    private readonly AudioControlService _audio;
    private readonly NetworkIntelligenceService _network;
    private readonly WindowsQuickControlsService _quickControls;
    private readonly LauncherIndexService _launcher;
    private readonly PersonaAndRecapService _personas;
    private readonly FileDropService _fileDrop;
    private readonly MiniToolsStateStore _miniToolsState;
    private readonly CurrencyExchangeService _currency;
    private readonly ChatGptLoopbackBridgeServer _chatGptBridge;

    private AppSettings _settings;
    private bool _isFocusActive;
    private string? _focusLabel;
    private DateTimeOffset? _focusStartedUtc;

    public UnifiedIntelligenceEngine(
        AgentEventRouter agentRouter,
        AppSettings settings,
        string? memoryStoragePath = null)
    {
        _agentRouter = agentRouter;
        _settings = settings;
        _radar = new DesktopActivityRadarService();
        _downloads = new DownloadActivityService();
        _context = new AdaptiveContextService();
        _collisionDetector = new AgentCollisionDetector();
        _memory = new DesktopMemoryService(memoryStoragePath);
        _clipboard = new ClipboardIntelligenceService();
        _performanceAdvisor = new PerformanceAdvisor();
        _quickCommand = new QuickCommandService();
        _modules = new Island.Core.Modules.ModuleRegistryService(settings);
        _unifiedActivity = new Island.Core.Activity.UnifiedActivityEngine();

        string? baseDir = string.IsNullOrWhiteSpace(memoryStoragePath) ? null : Path.GetDirectoryName(memoryStoragePath);
        _companion = new DailyCompanionService(baseDir is null ? null : Path.Combine(baseDir, "companion-data.json"));
        _weather = new WeatherService(baseDir is null ? null : Path.Combine(baseDir, "weather-cache.json"));
        _audio = new AudioControlService();
        _network = new NetworkIntelligenceService();
        _quickControls = new WindowsQuickControlsService();
        _launcher = new LauncherIndexService();
        _personas = new PersonaAndRecapService(baseDir is null ? null : Path.Combine(baseDir, "personas.json"));
        _fileDrop = new FileDropService(baseDir is null ? null : Path.Combine(baseDir, "filedrop-history.json"));
        _miniToolsState = new MiniToolsStateStore(baseDir is null ? null : Path.Combine(baseDir, "mini-tools-state.json"));
        _currency = new CurrencyExchangeService(baseDir is null ? null : Path.Combine(baseDir, "exchange-rates-cache.json"));
        _chatGptBridge = new ChatGptLoopbackBridgeServer(_agentRouter, () => _settings, json => _downloads.IngestBrowserDownloadPayload(json));

        ApplySettings(settings);
        _radar.ActivityObserved += OnRadarActivityObserved;
        _downloads.DownloadUpdated += OnDownloadActivityUpdated;
    }

    public DesktopActivityRadarService Radar => _radar;
    public DownloadActivityService Downloads => _downloads;
    public AdaptiveContextService Context => _context;
    public AgentCollisionDetector Collisions => _collisionDetector;
    public DesktopMemoryService Memory => _memory;
    public ClipboardIntelligenceService Clipboard => _clipboard;
    public PerformanceAdvisor PerformanceAdvisor => _performanceAdvisor;
    public QuickCommandService QuickCommand => _quickCommand;
    public Island.Core.Modules.ModuleRegistryService Modules => _modules;
    public Island.Core.Activity.UnifiedActivityEngine UnifiedActivity => _unifiedActivity;
    public DailyCompanionService Companion => _companion;
    public WeatherService Weather => _weather;
    public AudioControlService Audio => _audio;
    public NetworkIntelligenceService Network => _network;
    public WindowsQuickControlsService QuickControls => _quickControls;
    public LauncherIndexService Launcher => _launcher;
    public PersonaAndRecapService Personas => _personas;
    public FileDropService FileDrop => _fileDrop;
    public MiniToolsStateStore MiniToolsState => _miniToolsState;
    public CurrencyExchangeService Currency => _currency;
    public ChatGptLoopbackBridgeServer ChatGptBridge => _chatGptBridge;

    public bool IsFocusSessionActive => _isFocusActive;
    public string? FocusSessionLabel => _focusLabel;
    public TimeSpan FocusElapsed => _isFocusActive && _focusStartedUtc.HasValue
        ? DateTimeOffset.UtcNow - _focusStartedUtc.Value
        : TimeSpan.Zero;

    public event EventHandler<AdaptiveContextSnapshot>? ContextChanged;
    public event EventHandler<IReadOnlyList<AgentCollisionWarning>>? CollisionsUpdated;

    public void ApplySettings(AppSettings settings)
    {
        _settings = settings;
        _modules.ApplySettings(settings);
        _radar.IsEnabled = settings.ActivityRadarEnabled;
        _downloads.IsEnabled = settings.ActivityRadarEnabled && settings.RadarMonitorDownloads;
        _radar.Config = new DesktopRadarCategoryConfig
        {
            MonitorBuildsAndTests = settings.RadarMonitorBuilds,
            MonitorGitOperations = settings.RadarMonitorGit,
            MonitorDownloads = settings.RadarMonitorDownloads,
            MonitorArchivesAndInstalls = settings.RadarMonitorInstallsAndArchives,
            MonitorRendersAndExports = settings.RadarMonitorRenders,
            MonitorLongTerminalCommands = settings.RadarMonitorBuilds
        };

        _clipboard.IsEnabled = settings.ClipboardMonitoringEnabled;

        _agentRouter.HistoryEnabled = settings.DesktopMemoryEnabled;
        _memory.Policy = new DesktopMemoryPolicy
        {
            Enabled = settings.DesktopMemoryEnabled,
            RetentionDays = settings.DesktopMemoryRetentionDays,
            RecordActivities = settings.MemoryRecordActivities,
            RecordAgentSessions = settings.MemoryRecordAgents,
            RecordDownloads = settings.MemoryRecordDownloads,
            RecordPerformanceAlerts = true,
            ExcludedFolders = SplitCommaList(settings.DesktopMemoryExcludedFolders),
            ExcludedApps = SplitCommaList(settings.DesktopMemoryExcludedApps)
        };
        bool needLoopbackBridge = (settings.AgentIntelligenceEnabled && settings.AgentEnableChatGPT && settings.ChatGptBrowserBridgeEnabled)
            || (settings.ActivityRadarEnabled && settings.RadarMonitorDownloads);
        _chatGptBridge.StartOrRestart(
            settings.ChatGptBrowserBridgePort,
            needLoopbackBridge);
    }

    public bool RefreshAllDownloads(DateTimeOffset? nowUtc = null)
    {
        bool fsChanged = _downloads.RefreshActiveDownloads(nowUtc);
        bool bitsChanged = _downloads.SyncBitsDownloads(nowUtc);
        bool retired = RetireStaleDownloadActivities();
        return fsChanged || bitsChanged || retired;
    }

    private bool RetireStaleDownloadActivities()
    {
        var live = _downloads.GetActiveDownloads()
            .Select(d => d.DownloadId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _radar.RetireDownloadActivities(live) > 0;
    }

    public void SetFocusSession(bool active, string? label = "Deep Work")
    {
        _isFocusActive = active;
        _focusLabel = active ? label : null;
        _focusStartedUtc = active ? DateTimeOffset.UtcNow : null;
    }

    public IReadOnlyList<AgentCollisionWarning> RefreshCollisions()
    {
        var sessions = _agentRouter.GetSessionsSnapshot();
        var timeline = _agentRouter.GetTimelineSnapshot(limit: 80);
        var detected = _collisionDetector.DetectCollisions(sessions, timeline);
        CollisionsUpdated?.Invoke(this, detected);
        return detected;
    }

    public void OnAgentEventIngested(AgentEvent ev)
    {
        _radar.IngestAgentEvent(ev);

        // Persist meaningful milestone to Desktop Memory without storing prompt text
        if (ev.State is AgentActivityState.Completed or AgentActivityState.Failed or AgentActivityState.WaitingForApproval ||
            !string.IsNullOrWhiteSpace(ev.TestOutcome) ||
            ev.EventType is "SessionStart" or "Stop" or "TaskComplete")
        {
            _memory.Record(new DesktopMemoryEntry
            {
                Category = DesktopMemoryCategory.AgentSession,
                Title = $"{ev.AgentDisplayName}: {ev.TaskSummary}",
                Summary = !string.IsNullOrWhiteSpace(ev.FilePath)
                    ? $"{ev.State} · {Path.GetFileName(ev.FilePath)}"
                    : ev.State.ToString(),
                Application = ev.AgentDisplayName,
                ProjectName = ev.ProjectName,
                ProjectDirectory = ev.WorkingDirectory,
                ProviderOrSource = ev.AgentDisplayName,
                TargetPath = ev.FilePath,
                Outcome = !string.IsNullOrWhiteSpace(ev.ErrorMessage) ? ev.ErrorMessage : ev.State.ToString(),
                TimestampUtc = ev.TimestampUtc
            });
        }
    }

    public AdaptiveContextSnapshot EvaluateContext(
        string foregroundProcessName,
        string foregroundWindowTitle,
        bool isGameFullscreen,
        bool isVideoFullscreen,
        bool isMediaActivelyPlaying,
        string? mediaTitle,
        SystemMetricsSnapshot? metrics)
    {
        var prevMode = _context.Current.Mode;
        var activeActivities = _radar.GetActiveActivities().ToList();
        foreach (var dl in _downloads.GetActiveDownloads())
        {
            if (!activeActivities.Any(a => string.Equals(a.ActivityId, dl.DownloadId, StringComparison.OrdinalIgnoreCase)))
            {
                activeActivities.Add(ToRadarEvent(dl));
            }
        }

        var snap = _context.Evaluate(
            foregroundProcessName,
            foregroundWindowTitle,
            isGameFullscreen,
            isVideoFullscreen,
            isMediaActivelyPlaying,
            mediaTitle,
            _agentRouter.GetSessionsSnapshot(),
            activeActivities,
            _isFocusActive,
            _focusLabel,
            metrics,
            _settings.AdaptiveContextEnabled,
            _settings.ContextManualOverride);

        if (snap.Mode != prevMode)
            ContextChanged?.Invoke(this, snap);

        return snap;
    }

    public void StartDownloadsMonitoring(string? downloadsDirectory = null)
        => _downloads.StartMonitoring(downloadsDirectory);

    public void StopDownloadsMonitoring()
        => _downloads.StopMonitoring();

    public IReadOnlyList<PerformanceObservation> EvaluateHardwareHealth(SystemMetricsSnapshot metrics)
    {
        var all = _performanceAdvisor.Evaluate(metrics);
        var fresh = _performanceAdvisor.FilterWithCooldown(all);

        foreach (var obs in fresh)
        {
            _memory.Record(new DesktopMemoryEntry
            {
                Category = DesktopMemoryCategory.PerformanceAlert,
                Title = obs.Headline,
                Summary = obs.Detail,
                Application = "System Monitor",
                ProviderOrSource = "ROG Telemetry",
                Outcome = obs.Severity,
                TimestampUtc = obs.ObservedAtUtc
            });
        }

        return all;
    }

    public QuickCommandResult ExecuteQuickCommand(
        string? query,
        SystemMetricsSnapshot metrics,
        IReadOnlyList<CalendarEventItem> upcomingEvents)
    {
        var sessions = _agentRouter.GetSessionsSnapshot();
        var collisions = RefreshCollisions();
        var radar = _radar.GetRecentActivities(40);
        if (_launcher.LastIndexedUtc == DateTimeOffset.MinValue)
            _launcher.RefreshIndex(_modules, _settings.LauncherExcludedFolders);

        return _quickCommand.Evaluate(
            query,
            sessions,
            collisions,
            radar,
            _memory,
            metrics,
            upcomingEvents,
            _clipboard,
            _launcher,
            _companion,
            _personas);
    }

    private void OnRadarActivityObserved(object? sender, DesktopActivityEvent e)
    {
        if (e.Status is DesktopActivityStatus.Completed or DesktopActivityStatus.Failed)
        {
            var category = e.Kind switch
            {
                DesktopActivityKind.Build or DesktopActivityKind.Compilation or DesktopActivityKind.Tests => DesktopMemoryCategory.BuildOrTest,
                DesktopActivityKind.GitCommit or DesktopActivityKind.GitPush or DesktopActivityKind.GitPull => DesktopMemoryCategory.GitOperation,
                DesktopActivityKind.Download or DesktopActivityKind.Upload or DesktopActivityKind.ArchiveExtract => DesktopMemoryCategory.DownloadOrFile,
                _ => DesktopMemoryCategory.Activity
            };

            _memory.Record(new DesktopMemoryEntry
            {
                Category = category,
                Title = e.Title,
                Summary = e.Subtitle,
                Application = e.Application,
                ProjectName = e.ProjectName,
                ProjectDirectory = e.ProjectDirectory,
                ProviderOrSource = e.SourceSignal,
                TargetPath = e.TargetPath,
                Outcome = e.DisplayBadge,
                TimestampUtc = e.LastUpdatedAtUtc
            });
        }
    }

    private static IReadOnlyList<string> SplitCommaList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<string>();

        return raw.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .ToList();
    }

    private void OnDownloadActivityUpdated(object? sender, DownloadItem dl)
    {
        _radar.RecordExplicitActivity(ToRadarEvent(dl));
        RetireStaleDownloadActivities();
    }

    private static DesktopActivityEvent ToRadarEvent(DownloadItem dl)
    {
        var radarStatus = dl.Status switch
        {
            DownloadStatus.Completed => DesktopActivityStatus.Completed,
            DownloadStatus.Cancelled => DesktopActivityStatus.Cancelled,
            DownloadStatus.Failed or DownloadStatus.Interrupted => DesktopActivityStatus.Failed,
            _ => DesktopActivityStatus.Running
        };

        return new DesktopActivityEvent
        {
            ActivityId = dl.DownloadId,
            Kind = DesktopActivityKind.Download,
            Status = radarStatus,
            Title = dl.FileName,
            Subtitle = dl.FormattedSpeedAndEta,
            Application = dl.SourceApplication,
            ProjectName = dl.DestinationLabel,
            TargetPath = dl.DestinationPath,
            ProgressPercent = dl.ProgressPercent,
            BytesProcessed = dl.BytesDownloaded,
            TotalBytes = dl.TotalBytes,
            SourceSignal = "DownloadIntelligence",
            ErrorSummary = dl.ErrorReason,
            StartedAtUtc = dl.StartedUtc,
            LastUpdatedAtUtc = dl.LastUpdatedUtc,
            CompletedAtUtc = dl.CompletedUtc
        };
    }

    public IReadOnlyList<SystemActivityGroup> GetGroupedSystemActivity(int maxCount = 10)
    {
        var raw = _radar.GetRecentActivities(60)
            .Where(a => a.Kind != DesktopActivityKind.Download || a.Status != DesktopActivityStatus.Running)
            .ToList();

        var groups = raw
            .GroupBy(a =>
            {
                string cat = a.Kind switch
                {
                    DesktopActivityKind.Build or DesktopActivityKind.Compilation => "BUILD",
                    DesktopActivityKind.Tests => "TESTS",
                    DesktopActivityKind.GitCommit or DesktopActivityKind.GitPush or DesktopActivityKind.GitPull => "GIT",
                    DesktopActivityKind.Download or DesktopActivityKind.Upload => "DOWNLOAD",
                    DesktopActivityKind.Install or DesktopActivityKind.AppUpdate => "INSTALL",
                    DesktopActivityKind.ArchiveExtract => "EXTRACT",
                    DesktopActivityKind.ArchiveCreate => "ARCHIVE",
                    DesktopActivityKind.FileCopy or DesktopActivityKind.FileTransfer => "COPY",
                    DesktopActivityKind.FileMove => "MOVE",
                    DesktopActivityKind.FileDelete => "DELETE",
                    DesktopActivityKind.Render or DesktopActivityKind.VideoExport => "RENDER",
                    _ => "SYSTEM"
                };
                string proj = string.IsNullOrWhiteSpace(a.ProjectName) ? a.Application : a.ProjectName;
                return $"{cat}|{proj}|{a.ActivityId}";
            })
            .Select(g =>
            {
                var ordered = g.OrderByDescending(x => x.LastUpdatedAtUtc).ToList();
                var latest = ordered[0];
                string badge = latest.Kind switch
                {
                    DesktopActivityKind.Build or DesktopActivityKind.Compilation => "BUILD",
                    DesktopActivityKind.Tests => "TESTS",
                    DesktopActivityKind.GitCommit or DesktopActivityKind.GitPush or DesktopActivityKind.GitPull => "GIT",
                    DesktopActivityKind.Download or DesktopActivityKind.Upload => "DOWNLOAD",
                    DesktopActivityKind.Install or DesktopActivityKind.AppUpdate => "INSTALL",
                    DesktopActivityKind.ArchiveExtract => "EXTRACT",
                    DesktopActivityKind.ArchiveCreate => "ARCHIVE",
                    DesktopActivityKind.FileCopy or DesktopActivityKind.FileTransfer => "COPY",
                    DesktopActivityKind.FileMove => "MOVE",
                    DesktopActivityKind.FileDelete => "DELETE",
                    DesktopActivityKind.Render or DesktopActivityKind.VideoExport => "RENDER",
                    _ => "SYSTEM"
                };
                string proj = string.IsNullOrWhiteSpace(latest.ProjectName) ? latest.Application : latest.ProjectName;
                string headline = string.IsNullOrWhiteSpace(proj)
                    ? latest.Title
                    : (latest.Title.Contains(proj, StringComparison.OrdinalIgnoreCase) ? latest.Title : $"{proj} · {latest.Title}");
                return new SystemActivityGroup
                {
                    GroupKey = g.Key,
                    Kind = latest.Kind,
                    CategoryBadge = badge,
                    Headline = headline,
                    Subline = string.IsNullOrWhiteSpace(latest.Subtitle) ? latest.DisplayBadge : latest.Subtitle,
                    Status = latest.Status,
                    ProjectName = proj,
                    OperationCount = ordered.Count,
                    StartedAtUtc = ordered[^1].StartedAtUtc,
                    LastUpdatedAtUtc = latest.LastUpdatedAtUtc,
                    PrimaryActivityId = $"radar:{latest.ActivityId}",
                    ProgressPercent = latest.ProgressPercent,
                    Accuracy = latest.TelemetryAccuracy,
                    SourceApplication = latest.Application,
                    Details = ordered
                        .Take(6)
                        .Select(x => $"{ClockFormat.Long(x.LastUpdatedAtUtc.LocalDateTime)} · {x.Title}" + (string.IsNullOrWhiteSpace(x.Subtitle) ? "" : $" ({x.Subtitle})"))
                        .ToList()
                };
            })
            .OrderByDescending(g => g.Status == DesktopActivityStatus.Running)
            .ThenByDescending(g => g.LastUpdatedAtUtc)
            .Take(Math.Max(1, maxCount))
            .ToList();

        return groups;
    }

    public IReadOnlyList<RecentActivityEntry> GetRecentActivity(RecentActivityFilter? filter = null, int maxCount = 40, DateTimeOffset? nowUtc = null)
    {
        var f = filter ?? new RecentActivityFilter();
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var list = new List<RecentActivityEntry>();

        // 1. Completed / failed / interrupted agent tasks (exclude empty process-only placeholders and live active turns)
        foreach (var h in _agentRouter.GetHistorySnapshot(f.Agent, f.Project))
        {
            if (h.EventCount <= 0 && h.FinalState == AgentActivityState.Disconnected)
                continue;
            if (h.FinalState is not (AgentActivityState.Completed or AgentActivityState.Failed or AgentActivityState.Cancelled or AgentActivityState.Disconnected))
                continue;

            var liveMatch = _agentRouter.GetSession(h.SessionKey);
            if (liveMatch is not null && (liveMatch.HasConfirmedTaskActivity || liveMatch.IsRecentlyCompleted(now)))
                continue;

            var ts = h.EndedUtc ?? h.StartedUtc;
            string title = !string.IsNullOrWhiteSpace(h.TaskTitle)
                ? $"{h.AgentDisplayName} · {h.TaskTitle}"
                : $"{h.AgentDisplayName} · {(string.IsNullOrWhiteSpace(h.ProjectName) ? "Task" : h.ProjectName)}";

            string outcome = h.FinalState switch
            {
                AgentActivityState.Completed => string.IsNullOrWhiteSpace(h.TestOutcome) ? "Completed" : $"Completed · Tests {h.TestOutcome}",
                AgentActivityState.Failed => string.IsNullOrWhiteSpace(h.LastError) ? "Failed" : h.LastError,
                AgentActivityState.Cancelled => "Cancelled",
                _ => "Ended"
            };

            list.Add(new RecentActivityEntry
            {
                EntryId = $"hist:{h.SessionKey}",
                Category = RecentActivityCategory.AgentTasks,
                CategoryLabel = "Agent",
                Title = title,
                OutcomeSummary = outcome,
                Agent = h.Agent,
                ProjectName = h.ProjectName,
                TargetPath = h.WorkingDirectory,
                IsSuccess = h.FinalState == AgentActivityState.Completed,
                IsFailure = h.FinalState == AgentActivityState.Failed,
                Duration = TimeSpan.FromSeconds(Math.Max(0, h.DurationSeconds)),
                TimestampUtc = ts,
                OriginalEventSequence = h.TimelineNotes.ToList()
            });
        }

        // 2. Downloads (Completed / Failed / Cancelled / Interrupted)
        foreach (var dl in _downloads.GetRecentDownloads(30))
        {
            list.Add(new RecentActivityEntry
            {
                EntryId = dl.DownloadId,
                Category = RecentActivityCategory.Downloads,
                CategoryLabel = "Download",
                Title = dl.FileName,
                OutcomeSummary = $"{dl.Status} · {dl.FormattedSizeProgress} · {dl.SourceApplication}",
                ProjectName = dl.DestinationLabel,
                TargetPath = dl.DestinationPath,
                IsSuccess = dl.Status == DownloadStatus.Completed,
                IsFailure = dl.Status is DownloadStatus.Failed or DownloadStatus.Interrupted,
                Duration = (dl.CompletedUtc ?? dl.LastUpdatedUtc) - dl.StartedUtc,
                TimestampUtc = dl.CompletedUtc ?? dl.LastUpdatedUtc,
                OriginalEventSequence = new[]
                {
                    $"Started {ClockFormat.Long(dl.StartedUtc.LocalDateTime)} via {dl.SourceApplication}",
                    $"{dl.Status} {ClockFormat.Long(dl.LastUpdatedUtc.LocalDateTime)}"
                }
            });
        }

        // 3. Grouped Builds / Tests / Git / Install / Render
        foreach (var sys in GetGroupedSystemActivity(30))
        {
            if (sys.Status == DesktopActivityStatus.Running || sys.Kind == DesktopActivityKind.Download)
                continue;

            var cat = sys.Kind is DesktopActivityKind.Build or DesktopActivityKind.Compilation or DesktopActivityKind.Tests
                ? RecentActivityCategory.BuildsAndTests
                : RecentActivityCategory.GitAndSystem;

            list.Add(new RecentActivityEntry
            {
                EntryId = $"sys:{sys.GroupKey}:{sys.LastUpdatedAtUtc.ToUnixTimeSeconds()}",
                Category = cat,
                CategoryLabel = sys.CategoryBadge,
                Title = sys.Headline,
                OutcomeSummary = sys.Subline,
                ProjectName = sys.ProjectName,
                IsSuccess = sys.Status == DesktopActivityStatus.Completed,
                IsFailure = sys.Status == DesktopActivityStatus.Failed,
                Duration = sys.LastUpdatedAtUtc - sys.StartedAtUtc,
                TimestampUtc = sys.LastUpdatedAtUtc,
                OriginalEventSequence = sys.Details
            });
        }

        // 4. Performance health alerts from Desktop Memory
        foreach (var mem in _memory.Query(category: DesktopMemoryCategory.PerformanceAlert, limit: 15))
        {
            list.Add(new RecentActivityEntry
            {
                EntryId = $"perf:{mem.EntryId}",
                Category = RecentActivityCategory.GitAndSystem,
                CategoryLabel = "System Alert",
                Title = mem.Title,
                OutcomeSummary = mem.Summary,
                ProjectName = mem.ProjectName,
                IsSuccess = false,
                IsFailure = string.Equals(mem.Outcome, "Critical", StringComparison.OrdinalIgnoreCase),
                TimestampUtc = mem.TimestampUtc,
                OriginalEventSequence = new[] { $"{ClockFormat.Long(mem.TimestampUtc.LocalDateTime)} · {mem.Title}: {mem.Summary}" }
            });
        }

        // Apply filters
        IEnumerable<RecentActivityEntry> filtered = list;
        if (f.Agent.HasValue)
            filtered = filtered.Where(e => e.Agent == f.Agent.Value);

        if (!string.IsNullOrWhiteSpace(f.Project))
            filtered = filtered.Where(e => e.ProjectName.Contains(f.Project, StringComparison.OrdinalIgnoreCase));

        if (f.Category != RecentActivityCategory.All)
            filtered = filtered.Where(e => e.Category == f.Category);

        if (f.Period == RecentActivityTimePeriod.Today)
        {
            var localToday = now.LocalDateTime.Date;
            filtered = filtered.Where(e => e.TimestampUtc.LocalDateTime.Date == localToday);
        }
        else if (f.Period == RecentActivityTimePeriod.Last24Hours)
        {
            filtered = filtered.Where(e => (now - e.TimestampUtc) <= TimeSpan.FromHours(24));
        }

        return filtered
            .OrderByDescending(e => e.TimestampUtc)
            .Take(Math.Max(1, maxCount))
            .ToList();
    }

    public void Dispose()
    {
        _radar.ActivityObserved -= OnRadarActivityObserved;
        _downloads.DownloadUpdated -= OnDownloadActivityUpdated;
        _chatGptBridge.Dispose();
        _currency.Dispose();
        _weather.Dispose();
        _unifiedActivity.Dispose();
        _downloads.Dispose();
        _radar.Dispose();
    }
}
