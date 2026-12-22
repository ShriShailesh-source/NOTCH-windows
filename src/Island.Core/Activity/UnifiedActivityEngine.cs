using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.Core.Activity;

public enum UnifiedActivityCategory
{
    Download = 0,
    Media = 1,
    FocusSession = 2,
    Timer = 3,
    FileTransfer = 4,
    Agent = 5,
    Build = 6,
    Tests = 7,
    Notification = 8,
    BackgroundOperation = 9,
    Reminder = 10
}

public enum UnifiedActivityState
{
    Created = 0,
    Active = 1,
    Waiting = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5,
    Interrupted = 6,
    Unknown = 7
}

public enum UnifiedProgressMode
{
    Unavailable = 0,
    Indeterminate = 1,
    Determinate = 2
}

public sealed record UnifiedActivityItem
{
    public string ActivityId { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public UnifiedActivityCategory Category { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public UnifiedActivityState State { get; init; } = UnifiedActivityState.Created;
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public UnifiedProgressMode ProgressMode { get; init; } = UnifiedProgressMode.Unavailable;
    public double? ProgressValue { get; init; }
    public TimeSpan? EstimatedRemaining { get; init; }
    public string CompletionEstimateText { get; init; } = string.Empty;
    public IReadOnlyList<string> Actions { get; init; } = Array.Empty<string>();
    public int Priority { get; init; }
    public string? DetailKey { get; init; }
    public string? TargetPath { get; init; }
    public int AggregatedUpdateCount { get; init; } = 1;
    public TelemetryAccuracy Accuracy { get; init; } = TelemetryAccuracy.Indeterminate;
    public bool IsPinned { get; init; }

    /// <summary>
    /// Enforces progress truthfulness: 100% is emitted ONLY when State == Completed;
    /// active tasks stay strictly below 100 or indeterminate.
    /// </summary>
    public double? SafeProgressPercent => State switch
    {
        UnifiedActivityState.Completed => 100.0,
        UnifiedActivityState.Active or UnifiedActivityState.Waiting or UnifiedActivityState.Created =>
            ProgressMode == UnifiedProgressMode.Determinate && ProgressValue is >= 0.0 and < 100.0
                ? Math.Round(ProgressValue.Value, 1)
                : null,
        _ => null
    };

    public bool IsLive => State is UnifiedActivityState.Active or UnifiedActivityState.Waiting or UnifiedActivityState.Created;

    public bool IsRecentCompletion(DateTimeOffset? nowUtc = null) =>
        State == UnifiedActivityState.Completed &&
        ((nowUtc ?? DateTimeOffset.UtcNow) - UpdatedUtc) <= TimeSpan.FromSeconds(20);
}

/// <summary>
/// Shared unified activity stream uniting live focus timers, downloads, coding agents,
/// ChatGPT live generation, reminders, media sessions, builds/tests, and file transfers
/// into prioritized, deduplicated cards with strict progress honesty.
/// </summary>
public sealed class UnifiedActivityEngine : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<string, UnifiedActivityItem> _customActivities = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dismissedIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pinnedIds = new(StringComparer.Ordinal);
    private List<UnifiedActivityItem> _latestPrioritized = new();
    private bool _disposed;

    public event EventHandler<IReadOnlyList<UnifiedActivityItem>>? ActivitiesChanged;

    public void DismissActivity(string activityId)
    {
        if (string.IsNullOrWhiteSpace(activityId)) return;
        lock (_sync)
        {
            _dismissedIds.Add(activityId);
            _pinnedIds.Remove(activityId);
        }
    }

    public void TogglePinActivity(string activityId)
    {
        if (string.IsNullOrWhiteSpace(activityId)) return;
        lock (_sync)
        {
            if (!_pinnedIds.Add(activityId))
                _pinnedIds.Remove(activityId);
        }
    }

    public void UpsertCustomActivity(UnifiedActivityItem item)
    {
        if (_disposed) return;
        ArgumentNullException.ThrowIfNull(item);

        lock (_sync)
        {
            if (_customActivities.TryGetValue(item.ActivityId, out var existing))
            {
                item = item with
                {
                    CreatedUtc = existing.CreatedUtc,
                    AggregatedUpdateCount = existing.AggregatedUpdateCount + 1
                };
            }
            _customActivities[item.ActivityId] = SanitizeProgress(item);

            if (_customActivities.Count > 32)
            {
                var oldestCompleted = _customActivities.Values
                    .Where(a => !a.IsLive && a.ActivityId != item.ActivityId)
                    .OrderBy(a => a.UpdatedUtc)
                    .FirstOrDefault();
                if (oldestCompleted is not null)
                    _customActivities.Remove(oldestCompleted.ActivityId);
            }
        }
    }

    public bool RemoveCustomActivity(string activityId)
    {
        if (string.IsNullOrWhiteSpace(activityId)) return false;
        bool removed;
        lock (_sync)
            removed = _customActivities.Remove(activityId);
        return removed;
    }

    public IReadOnlyList<UnifiedActivityItem> BuildSnapshot(
        IReadOnlyList<AgentSession>? agentSessions,
        IReadOnlyList<DownloadItem>? downloads,
        LiveActivitySnapshot? focusSnapshot,
        MediaSessionInfo? media,
        IReadOnlyList<DesktopActivityEvent>? radarEvents = null,
        DateTimeOffset? nowUtc = null)
    {
        if (_disposed)
            return Array.Empty<UnifiedActivityItem>();

        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var list = new List<UnifiedActivityItem>();

        // 1. Focus / Countdown Live Activity
        if (focusSnapshot is { IsActive: true })
        {
            double fracPct = Math.Clamp(focusSnapshot.ProgressFraction * 100.0, 0.0, 99.4);
            list.Add(new UnifiedActivityItem
            {
                ActivityId = "focus:primary",
                Provider = "ISLAND Focus",
                Category = UnifiedActivityCategory.FocusSession,
                Title = focusSnapshot.Label,
                Description = focusSnapshot.IsRunning
                    ? $"{focusSnapshot.FormattedRemaining} remaining"
                    : $"Paused · {focusSnapshot.FormattedRemaining}",
                State = focusSnapshot.IsRunning ? UnifiedActivityState.Active : UnifiedActivityState.Waiting,
                CreatedUtc = now,
                UpdatedUtc = now,
                ProgressMode = UnifiedProgressMode.Determinate,
                ProgressValue = fracPct,
                EstimatedRemaining = focusSnapshot.Remaining,
                Priority = focusSnapshot.Remaining.TotalSeconds <= 60 ? 92 : 76,
                Actions = new[] { focusSnapshot.IsRunning ? "Pause" : "Resume", "Open" },
                DetailKey = nameof(IslandState.LiveActivity)
            });
        }

        // 2. Confirmed AI Agent Tasks & ChatGPT Live Responses (exclude passive ProcessOnly placeholders)
        if (agentSessions is not null)
        {
            foreach (var s in agentSessions)
            {
                bool isComposingBrowser = s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver && s.State == AgentActivityState.Composing;
                if (!s.HasConfirmedTaskActivity && !isComposingBrowser && !s.IsRecentlyCompleted(now) && s.State != AgentActivityState.Failed)
                    continue;

                var state = s.State switch
                {
                    AgentActivityState.WaitingForApproval or AgentActivityState.WaitingForUserInput => UnifiedActivityState.Waiting,
                    AgentActivityState.Completed => UnifiedActivityState.Completed,
                    AgentActivityState.Failed => UnifiedActivityState.Failed,
                    AgentActivityState.Cancelled => UnifiedActivityState.Cancelled,
                    AgentActivityState.Disconnected => UnifiedActivityState.Interrupted,
                    AgentActivityState.Composing => UnifiedActivityState.Created,
                    AgentActivityState.Unknown or AgentActivityState.Discovered => UnifiedActivityState.Unknown,
                    _ => UnifiedActivityState.Active
                };

                bool isBrowserUi = s.DetectionMethod == AgentDetectionMethod.BrowserUiObserver;
                var prog = s.ProgressSnapshot;
                var mode = isBrowserUi
                    ? (state == UnifiedActivityState.Active ? UnifiedProgressMode.Indeterminate : UnifiedProgressMode.Unavailable)
                    : (state == UnifiedActivityState.Completed
                        ? UnifiedProgressMode.Determinate
                        : (prog.Percent.HasValue ? UnifiedProgressMode.Determinate : (isComposingBrowser ? UnifiedProgressMode.Unavailable : UnifiedProgressMode.Indeterminate)));

                list.Add(new UnifiedActivityItem
                {
                    ActivityId = $"agent:{s.SessionKey}",
                    Provider = s.AgentDisplayName,
                    Category = UnifiedActivityCategory.Agent,
                    Title = !string.IsNullOrWhiteSpace(s.TaskTitle) ? s.TaskTitle : s.AgentDisplayName,
                    Description = !string.IsNullOrWhiteSpace(s.LastActionLabel) ? s.LastActionLabel : s.CompactStatusText,
                    State = state,
                    CreatedUtc = s.TaskStartedUtc != default ? s.TaskStartedUtc : s.StartedUtc,
                    UpdatedUtc = s.UpdatedUtc,
                    ProgressMode = mode,
                    ProgressValue = prog.Percent,
                    EstimatedRemaining = prog.EstimatedRemaining,
                    CompletionEstimateText = prog.CompletionEstimateText,
                    Priority = state == UnifiedActivityState.Waiting
                        ? 96
                        : (state == UnifiedActivityState.Failed
                            ? 88
                            : (isComposingBrowser
                                ? (s.TabActive ? 76 : 64)
                                : (state == UnifiedActivityState.Completed
                                    ? 72
                                    : (s.TabActive ? 86 : 85)))),
                    Actions = new[] { "Open" },
                    DetailKey = s.SessionKey,
                    AggregatedUpdateCount = s.EventCount,
                    Accuracy = prog.ConfidenceMode switch
                    {
                        ProgressConfidenceMode.Exact or ProgressConfidenceMode.Completed => TelemetryAccuracy.ExactTelemetry,
                        ProgressConfidenceMode.Determinate => TelemetryAccuracy.EstimatedTelemetry,
                        ProgressConfidenceMode.Indeterminate => TelemetryAccuracy.Indeterminate,
                        _ => TelemetryAccuracy.Unavailable
                    }
                });
            }
        }

        // 3. Active & freshly completed Downloads
        if (downloads is not null)
        {
            foreach (var dl in downloads)
            {
                if (!dl.IsActive && (now - (dl.CompletedUtc ?? dl.LastUpdatedUtc)) > TimeSpan.FromSeconds(25))
                    continue;

                var state = dl.Status switch
                {
                    DownloadStatus.Completed => UnifiedActivityState.Completed,
                    DownloadStatus.Paused => UnifiedActivityState.Waiting,
                    DownloadStatus.Cancelled => UnifiedActivityState.Cancelled,
                    DownloadStatus.Interrupted or DownloadStatus.Failed => UnifiedActivityState.Failed,
                    _ => UnifiedActivityState.Active
                };

                list.Add(new UnifiedActivityItem
                {
                    ActivityId = $"dl:{dl.DownloadId}",
                    Provider = string.IsNullOrWhiteSpace(dl.SourceApplication) ? "Browser" : dl.SourceApplication,
                    Category = UnifiedActivityCategory.Download,
                    Title = dl.FileName,
                    Description = $"{dl.FormattedSizeProgress} · {dl.FormattedSpeedAndEta}",
                    State = state,
                    CreatedUtc = dl.StartedUtc,
                    UpdatedUtc = dl.LastUpdatedUtc,
                    ProgressMode = dl.ProgressPercent.HasValue || state == UnifiedActivityState.Completed
                        ? UnifiedProgressMode.Determinate
                        : UnifiedProgressMode.Indeterminate,
                    ProgressValue = dl.ProgressPercent,
                    EstimatedRemaining = dl.EstimatedRemaining,
                    Priority = 88,
                    Actions = new[] { "Open", "Show in Explorer" },
                    DetailKey = dl.DownloadId,
                    TargetPath = dl.DestinationPath,
                    Accuracy = dl.ProgressPercent.HasValue
                        ? (dl.EstimatedRemaining.HasValue ? TelemetryAccuracy.EstimatedTelemetry : TelemetryAccuracy.ExactTelemetry)
                        : TelemetryAccuracy.Indeterminate
                });
            }
        }

        // 4. Active Desktop Builds / Tests / Explorer Copies / Installs / Archives / Renders
        if (radarEvents is not null)
        {
            foreach (var ev in radarEvents)
            {
                if (!ev.IsActive || (ev.Kind == DesktopActivityKind.Download && string.Equals(ev.SourceSignal, "DownloadIntelligence", StringComparison.OrdinalIgnoreCase)))
                    continue;

                var cat = ev.Kind switch
                {
                    DesktopActivityKind.Build or DesktopActivityKind.Compilation => UnifiedActivityCategory.Build,
                    DesktopActivityKind.Tests => UnifiedActivityCategory.Tests,
                    DesktopActivityKind.FileCopy or DesktopActivityKind.FileMove or DesktopActivityKind.FileDelete
                        or DesktopActivityKind.FileTransfer or DesktopActivityKind.ArchiveExtract or DesktopActivityKind.ArchiveCreate
                        => UnifiedActivityCategory.FileTransfer,
                    _ => UnifiedActivityCategory.BackgroundOperation
                };

                list.Add(new UnifiedActivityItem
                {
                    ActivityId = $"radar:{ev.ActivityId}",
                    Provider = string.IsNullOrWhiteSpace(ev.Application) ? "Windows" : ev.Application,
                    Category = cat,
                    Title = ev.Title,
                    Description = ev.Subtitle,
                    State = UnifiedActivityState.Active,
                    CreatedUtc = ev.StartedAtUtc,
                    UpdatedUtc = ev.LastUpdatedAtUtc,
                    ProgressMode = ev.ProgressPercent.HasValue ? UnifiedProgressMode.Determinate : UnifiedProgressMode.Indeterminate,
                    ProgressValue = ev.ProgressPercent,
                    Priority = cat == UnifiedActivityCategory.FileTransfer
                        ? (ev.TelemetryAccuracy == TelemetryAccuracy.ExactTelemetry ? 90 : 80)
                        : (cat is UnifiedActivityCategory.Build or UnifiedActivityCategory.Tests
                            ? (ev.SourceSignal.StartsWith("Agent:", StringComparison.OrdinalIgnoreCase) ? 74 : 84)
                            : 68),
                    DetailKey = ev.ActivityId,
                    TargetPath = ev.TargetPath,
                    Accuracy = ev.TelemetryAccuracy
                });
            }
        }

        // 5. Actively playing Media session (never elevates paused Chrome/Spotify tabs!)
        if (media is { HasActiveSession: true, IsActivelyPlaying: true })
        {
            double? pct = media.Duration.TotalSeconds > 1
                ? Math.Clamp((media.Position.TotalSeconds / media.Duration.TotalSeconds) * 100.0, 0.0, 99.5)
                : null;

            list.Add(new UnifiedActivityItem
            {
                ActivityId = $"media:{media.SourceAppId}",
                Provider = string.IsNullOrWhiteSpace(media.SourceAppId) ? "Media" : media.SourceAppId,
                Category = UnifiedActivityCategory.Media,
                Title = media.Title,
                Description = string.IsNullOrWhiteSpace(media.Artist) ? "Playing" : media.Artist,
                State = UnifiedActivityState.Active,
                CreatedUtc = now,
                UpdatedUtc = now,
                ProgressMode = pct.HasValue ? UnifiedProgressMode.Determinate : UnifiedProgressMode.Unavailable,
                ProgressValue = pct,
                Priority = 60,
                Actions = new[] { "Pause", "Next", "Open" },
                DetailKey = nameof(IslandState.Media)
            });
        }

        // 6. Custom Activities (Reminders, File Drop transfers, Timers)
        lock (_sync)
        {
            foreach (var custom in _customActivities.Values)
            {
                if (custom.IsLive || custom.IsRecentCompletion(now))
                    list.Add(SanitizeProgress(custom));
            }
        }

        List<UnifiedActivityItem> ordered;
        lock (_sync)
        {
            ordered = list
                .Where(i => !_dismissedIds.Contains(i.ActivityId))
                .Select(i => _pinnedIds.Contains(i.ActivityId) ? i with { IsPinned = true } : i)
                .OrderByDescending(i => i.IsPinned)
                .ThenByDescending(i => i.State == UnifiedActivityState.Waiting)
                .ThenByDescending(i => i.IsLive)
                .ThenByDescending(i => i.Priority)
                .ThenByDescending(i => i.UpdatedUtc)
                .ToList();
            _latestPrioritized = ordered;
        }
        ActivitiesChanged?.Invoke(this, ordered);
        return ordered;
    }

    public IReadOnlyList<UnifiedActivityItem> GetLatestSnapshot()
    {
        lock (_sync) return _latestPrioritized.ToList();
    }

    private static UnifiedActivityItem SanitizeProgress(UnifiedActivityItem item)
    {
        if (item.State == UnifiedActivityState.Completed)
            return item with { ProgressMode = UnifiedProgressMode.Determinate, ProgressValue = 100.0 };

        if (item.State is UnifiedActivityState.Failed or UnifiedActivityState.Cancelled or UnifiedActivityState.Interrupted or UnifiedActivityState.Unknown)
            return item with { ProgressValue = null };

        if (item.ProgressMode != UnifiedProgressMode.Determinate || item.ProgressValue is null or < 0.0 or >= 100.0)
            return item with { ProgressValue = null };

        return item;
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_sync)
        {
            _customActivities.Clear();
            _latestPrioritized.Clear();
        }
    }
}
