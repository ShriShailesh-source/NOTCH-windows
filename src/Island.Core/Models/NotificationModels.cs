namespace Island.Core.Models;

public enum NotificationKind
{
    Info = 0,
    Media = 1,
    Battery = 2,
    System = 3,
    WindowsToast = 4,
    AgentDone = 5,
    AgentWaiting = 6,
    AgentError = 7,
    TimerDone = 8,
    Update = 9,
    WhileAway = 10
}

public enum NotificationPriority
{
    Low = 0,
    Normal = 1,
    High = 2
}

public sealed record IslandNotification
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public NotificationKind Kind { get; init; } = NotificationKind.Info;
    public NotificationPriority Priority { get; init; } = NotificationPriority.Normal;
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(4);
    public string SourceApp { get; init; } = string.Empty;
    public byte[]? ThumbnailBytes { get; init; }
    /// <summary>Set for agent alerts, so a click can open that session.</summary>
    public string? AgentSessionKey { get; init; }
    public Intelligence.AgentKind? Agent { get; init; }
    /// <summary>Has no time limit. Anything newer is shown first, then this comes back.</summary>
    public bool StaysUntilHandled { get; init; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
}
