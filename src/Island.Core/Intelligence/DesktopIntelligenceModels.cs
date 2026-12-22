using System.Text.Json.Serialization;

namespace Island.Core.Intelligence;

public enum DesktopActivityKind
{
    Build,
    Compilation,
    Tests,
    GitCommit,
    GitPush,
    GitPull,
    Download,
    Upload,
    FileCopy,
    ArchiveExtract,
    Install,
    AppUpdate,
    Render,
    VideoExport,
    TerminalCommand,
    Backup,
    FileTransfer,
    Other,
    FileMove,
    FileDelete,
    ArchiveCreate
}

public enum TelemetryAccuracy
{
    ExactTelemetry = 0,
    EstimatedTelemetry = 1,
    Indeterminate = 2,
    Unavailable = 3
}

public enum DesktopActivityStatus
{
    Running,
    Completed,
    Failed,
    Cancelled
}

public enum DesktopContextMode
{
    Ambient = 0,
    Coding = 1,
    Media = 2,
    Gaming = 3,
    StudyFocus = 4,
    Meeting = 5,
    Downloading = 6,
    Work = 7,
    Creative = 8
}

public sealed record DesktopActivityEvent
{
    public string ActivityId { get; init; } = Guid.NewGuid().ToString("N");
    public DesktopActivityKind Kind { get; init; } = DesktopActivityKind.Other;
    public DesktopActivityStatus Status { get; init; } = DesktopActivityStatus.Running;
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Application { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public string ProjectDirectory { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public string SourceSignal { get; init; } = "Observed";
    public int? ProcessId { get; init; }
    public double? ProgressPercent { get; init; }
    public long? BytesProcessed { get; init; }
    public long? TotalBytes { get; init; }
    public TelemetryAccuracy TelemetryAccuracy { get; init; } = TelemetryAccuracy.Indeterminate;
    public string SpeedOrRateText { get; init; } = string.Empty;
    public string ErrorSummary { get; init; } = string.Empty;
    public DateTimeOffset StartedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAtUtc { get; init; }

    [JsonIgnore]
    public bool IsActive => Status == DesktopActivityStatus.Running;

    [JsonIgnore]
    public TimeSpan Duration => (CompletedAtUtc ?? DateTimeOffset.UtcNow) - StartedAtUtc;

    [JsonIgnore]
    public string DisplayBadge => Kind switch
    {
        DesktopActivityKind.Build or DesktopActivityKind.Compilation =>
            Status == DesktopActivityStatus.Failed ? "BUILD FAILED" :
            Status == DesktopActivityStatus.Completed ? "BUILT" : "BUILDING",
        DesktopActivityKind.Tests =>
            Status == DesktopActivityStatus.Failed ? "TESTS FAILED" :
            Status == DesktopActivityStatus.Completed ? "TESTS PASSED" : "TESTING",
        DesktopActivityKind.GitCommit => "GIT COMMIT",
        DesktopActivityKind.GitPush => "GIT PUSHED",
        DesktopActivityKind.GitPull => "GIT PULLED",
        DesktopActivityKind.Download =>
            Status == DesktopActivityStatus.Completed ? "DOWNLOADED" : "DOWNLOADING",
        DesktopActivityKind.ArchiveExtract =>
            Status == DesktopActivityStatus.Completed ? "EXTRACTED" : "EXTRACTING",
        DesktopActivityKind.ArchiveCreate =>
            Status == DesktopActivityStatus.Completed ? "ARCHIVED" : "ARCHIVING",
        DesktopActivityKind.VideoExport or DesktopActivityKind.Render =>
            Status == DesktopActivityStatus.Completed ? "EXPORT COMPLETED" : "RENDERING",
        DesktopActivityKind.Install or DesktopActivityKind.AppUpdate =>
            Status == DesktopActivityStatus.Completed ? "INSTALLED" : "INSTALLING",
        DesktopActivityKind.FileCopy or DesktopActivityKind.FileTransfer =>
            Status == DesktopActivityStatus.Completed ? "COPIED" : "COPYING",
        DesktopActivityKind.FileMove =>
            Status == DesktopActivityStatus.Completed ? "MOVED" : "MOVING",
        DesktopActivityKind.FileDelete =>
            Status == DesktopActivityStatus.Completed ? "DELETED" : "DELETING",
        DesktopActivityKind.TerminalCommand =>
            Status == DesktopActivityStatus.Failed ? "CMD FAILED" :
            Status == DesktopActivityStatus.Completed ? "CMD DONE" : "RUNNING CMD",
        _ => Status.ToString().ToUpperInvariant()
    };
}

public sealed record DesktopRadarCategoryConfig
{
    public bool MonitorBuildsAndTests { get; init; } = true;
    public bool MonitorGitOperations { get; init; } = true;
    public bool MonitorDownloads { get; init; } = true;
    public bool MonitorArchivesAndInstalls { get; init; } = true;
    public bool MonitorRendersAndExports { get; init; } = true;
    public bool MonitorLongTerminalCommands { get; init; } = true;

    public bool IsEnabled(DesktopActivityKind kind) => kind switch
    {
        DesktopActivityKind.Build or DesktopActivityKind.Compilation or DesktopActivityKind.Tests => MonitorBuildsAndTests,
        DesktopActivityKind.GitCommit or DesktopActivityKind.GitPush or DesktopActivityKind.GitPull => MonitorGitOperations,
        DesktopActivityKind.Download or DesktopActivityKind.Upload => MonitorDownloads,
        DesktopActivityKind.ArchiveExtract or DesktopActivityKind.ArchiveCreate or DesktopActivityKind.Install or DesktopActivityKind.AppUpdate or DesktopActivityKind.FileCopy or DesktopActivityKind.FileMove or DesktopActivityKind.FileDelete or DesktopActivityKind.FileTransfer or DesktopActivityKind.Backup => MonitorArchivesAndInstalls,
        DesktopActivityKind.Render or DesktopActivityKind.VideoExport => MonitorRendersAndExports,
        DesktopActivityKind.TerminalCommand => MonitorLongTerminalCommands,
        _ => true
    };
}

public sealed record AdaptiveContextSnapshot
{
    public DesktopContextMode Mode { get; init; } = DesktopContextMode.Ambient;
    public string ModeLabel { get; init; } = "Ambient";
    public string Reason { get; init; } = string.Empty;
    public string ForegroundAppName { get; init; } = string.Empty;
    public string ForegroundWindowTitle { get; init; } = string.Empty;
    public string? PrimarySubject { get; init; }
    public string? SecondaryCue { get; init; }
    public bool SuppressNonCriticalNotifications { get; init; }
    public DateTimeOffset EvaluatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record AgentCollisionWarning
{
    public string CollisionId { get; init; } = Guid.NewGuid().ToString("N");
    public string Severity { get; init; } = "Warning";
    public string CollisionType { get; init; } = "ConcurrentFileWrite";
    public string ProjectName { get; init; } = string.Empty;
    public string ProjectDirectory { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string EvidenceSummary { get; init; } = string.Empty;
    public IReadOnlyList<string> InvolvedSessionKeys { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> InvolvedProviders { get; init; } = Array.Empty<string>();
    public DateTimeOffset DetectedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record AgentAttentionItem
{
    public string ItemId { get; init; } = Guid.NewGuid().ToString("N");
    public string SessionKey { get; init; } = string.Empty;
    public AgentKind Provider { get; init; }
    public string AgentName { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public string ProjectDirectory { get; init; } = string.Empty;
    public string Category { get; init; } = "Notification";
    public string Title { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public int Priority { get; init; }
    public string? RelevantFilePath { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record AgentProjectGroup
{
    public string ProjectName { get; init; } = string.Empty;
    public string ProjectDirectory { get; init; } = string.Empty;
    public int ActiveCount { get; init; }
    public int AttentionCount { get; init; }
    public IReadOnlyList<AgentSession> Sessions { get; init; } = Array.Empty<AgentSession>();
    public IReadOnlyList<string> ActiveFiles { get; init; } = Array.Empty<string>();
    public bool HasCollisionWarning { get; init; }
    public string SummaryLine { get; init; } = string.Empty;
}

public enum ClipboardContentKind
{
    Text,
    Code,
    Url,
    Image,
    ErrorMessage,
    Table,
    StructuredData
}

public sealed record ClipboardPreviewEntry
{
    public string EntryId { get; init; } = Guid.NewGuid().ToString("N");
    public ClipboardContentKind Kind { get; init; } = ClipboardContentKind.Text;
    public string Title { get; init; } = string.Empty;
    public string PreviewText { get; init; } = string.Empty;
    public string SecondaryNote { get; init; } = string.Empty;
    public string DetectedLanguageOrFormat { get; init; } = string.Empty;
    public bool WasRedactedForPrivacy { get; init; }
    public int LineCount { get; init; }
    public int CharacterCount { get; init; }
    public string? ImagePath { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public enum DesktopMemoryCategory
{
    Activity,
    AgentSession,
    BuildOrTest,
    GitOperation,
    DownloadOrFile,
    PerformanceAlert,
    CalendarEvent
}

public sealed record DesktopMemoryEntry
{
    public string EntryId { get; init; } = Guid.NewGuid().ToString("N");
    public DesktopMemoryCategory Category { get; init; } = DesktopMemoryCategory.Activity;
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string Application { get; init; } = string.Empty;
    public string ProjectName { get; init; } = string.Empty;
    public string ProjectDirectory { get; init; } = string.Empty;
    public string ProviderOrSource { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public string Outcome { get; init; } = string.Empty;
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record QuickCommandResult
{
    public string Query { get; init; } = string.Empty;
    public bool Matched { get; init; }
    public string Headline { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string? ActionKind { get; init; }
    public string? ActionTarget { get; init; }
    public bool RequiresConfirmation { get; init; }
    public string? ConfirmationPrompt { get; init; }
    public IReadOnlyList<QuickCommandResultItem> Items { get; init; } = Array.Empty<QuickCommandResultItem>();
}

public sealed record QuickCommandResultItem
{
    public string Label { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
    public string? TargetPath { get; init; }
    public string? ActionKind { get; init; }
    public DateTimeOffset? TimestampUtc { get; init; }
}

public enum DownloadStatus
{
    Downloading = 0,
    Completed = 1,
    Cancelled = 2,
    Interrupted = 3,
    Failed = 4,
    Paused = 5
}

public sealed record DownloadItem
{
    public string DownloadId { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string DestinationPath { get; init; } = string.Empty;
    public string DestinationLabel { get; init; } = "Downloads";
    public string SourceApplication { get; init; } = "Browser";
    public string SafeDomain { get; init; } = string.Empty;
    public long BytesDownloaded { get; init; }
    public long? TotalBytes { get; init; }
    public double? SpeedBytesPerSecond { get; init; }
    public TimeSpan? EstimatedRemaining { get; init; }
    public DownloadStatus Status { get; init; } = DownloadStatus.Downloading;
    public string ErrorReason { get; init; } = string.Empty;
    public bool IsConfirmedDownload { get; init; } = true;
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedUtc { get; init; }

    [JsonIgnore]
    public double? ProgressPercent =>
        Status == DownloadStatus.Completed
            ? 100.0
            : (TotalBytes.HasValue && TotalBytes.Value > 0
                ? Math.Clamp(BytesDownloaded * 100.0 / TotalBytes.Value, 0.0, 99.4)
                : null);

    [JsonIgnore]
    public bool IsActive => Status is DownloadStatus.Downloading or DownloadStatus.Paused;

    [JsonIgnore]
    public string FormattedSizeProgress =>
        TotalBytes.HasValue && TotalBytes.Value > 0
            ? $"{FormatBytes(BytesDownloaded)} / {FormatBytes(TotalBytes.Value)}"
            : $"{FormatBytes(BytesDownloaded)} received";

    [JsonIgnore]
    public string FormattedSpeedAndEta
    {
        get
        {
            if (Status == DownloadStatus.Completed)
                return $"{SourceApplication} · Completed";
            if (Status == DownloadStatus.Paused)
                return $"{SourceApplication} · Paused";
            if (Status == DownloadStatus.Cancelled)
                return $"{SourceApplication} · Cancelled";
            if (Status == DownloadStatus.Interrupted)
                return $"{SourceApplication} · Interrupted";
            if (Status == DownloadStatus.Failed)
                return string.IsNullOrWhiteSpace(ErrorReason) ? $"{SourceApplication} · Failed" : ErrorReason;

            var parts = new List<string>();
            if (SpeedBytesPerSecond.HasValue && SpeedBytesPerSecond.Value >= 1024)
                parts.Add($"{FormatBytes((long)SpeedBytesPerSecond.Value)}/s");

            if (EstimatedRemaining.HasValue)
            {
                parts.Add($"Approximately {FormatEta(EstimatedRemaining.Value)} remaining");
            }
            else if (!TotalBytes.HasValue)
            {
                parts.Add("Progress unavailable");
            }

            return parts.Count > 0
                ? string.Join(" · ", parts)
                : $"Downloading · {SourceApplication}";
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }

    public static string FormatEta(TimeSpan eta)
    {
        if (eta.TotalHours >= 1)
            return $"{(int)eta.TotalHours}h {eta.Minutes}m";
        if (eta.TotalMinutes >= 1)
            return $"{(int)eta.TotalMinutes}m {eta.Seconds}s";
        return $"{Math.Max(1, (int)Math.Ceiling(eta.TotalSeconds))}s";
    }
}

public sealed record SystemActivityGroup
{
    public string GroupKey { get; init; } = string.Empty;
    public DesktopActivityKind Kind { get; init; }
    public string CategoryBadge { get; init; } = string.Empty;
    public string Headline { get; init; } = string.Empty;
    public string Subline { get; init; } = string.Empty;
    public DesktopActivityStatus Status { get; init; }
    public string ProjectName { get; init; } = string.Empty;
    public int OperationCount { get; init; } = 1;
    public DateTimeOffset StartedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<string> Details { get; init; } = Array.Empty<string>();
    public string PrimaryActivityId { get; init; } = string.Empty;
    public double? ProgressPercent { get; init; }
    public TelemetryAccuracy Accuracy { get; init; } = TelemetryAccuracy.Indeterminate;
    public string SourceApplication { get; init; } = string.Empty;
}

public enum RecentActivityCategory
{
    All = 0,
    AgentTasks = 1,
    BuildsAndTests = 2,
    Downloads = 3,
    GitAndSystem = 4
}

public enum RecentActivityTimePeriod
{
    AllTime = 0,
    Today = 1,
    Last24Hours = 2
}

public sealed record RecentActivityEntry
{
    public string EntryId { get; init; } = string.Empty;
    public RecentActivityCategory Category { get; init; }
    public string CategoryLabel { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string OutcomeSummary { get; init; } = string.Empty;
    public AgentKind? Agent { get; init; }
    public string ProjectName { get; init; } = string.Empty;
    public string TargetPath { get; init; } = string.Empty;
    public bool IsSuccess { get; init; } = true;
    public bool IsFailure { get; init; }
    public TimeSpan Duration { get; init; }
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<string> OriginalEventSequence { get; init; } = Array.Empty<string>();
}

public sealed record RecentActivityFilter(
    AgentKind? Agent = null,
    string? Project = null,
    RecentActivityCategory Category = RecentActivityCategory.All,
    RecentActivityTimePeriod Period = RecentActivityTimePeriod.AllTime);
