namespace Island.Core.Models;

public sealed record CalendarDayCell(
    DateOnly Date,
    bool IsCurrentMonth,
    bool IsToday,
    bool IsSelected,
    bool HasEvents);

public sealed record CalendarEventItem(
    string Id,
    string Subject,
    DateTimeOffset StartTime,
    TimeSpan Duration,
    string Location,
    bool IsAllDay,
    string Description = "",
    int? ReminderMinutesBefore = null,
    bool IsLocalEditable = false,
    DateOnly? EventDate = null,
    string? JoinUrl = null)
{
    public DateTimeOffset EndTime => StartTime.Add(Duration);

    public string TimeSummary => IsAllDay
        ? "All day"
        : $"{ClockFormat.Short(StartTime.LocalDateTime)} – {ClockFormat.Short(EndTime.LocalDateTime)}";

    public string SourceLabel => IsLocalEditable ? "ISLAND" : "Windows";
}

public sealed class LocalCalendarEventRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public bool IsAllDay { get; set; }
    public string Location { get; set; } = string.Empty;
    public int? ReminderMinutesBefore { get; set; }
    public bool ReminderDispatched { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record CalendarEventDraft(
    string? ExistingId,
    string Title,
    string Description,
    DateOnly Date,
    TimeOnly StartTime,
    TimeOnly EndTime,
    bool IsAllDay,
    string Location,
    int? ReminderMinutesBefore);

public sealed record CalendarMonthSnapshot(
    int Year,
    int Month,
    DateOnly Today,
    DateOnly SelectedDate,
    IReadOnlyList<CalendarDayCell> Days,
    IReadOnlyList<CalendarEventItem> SelectedDateEvents,
    bool WindowsCalendarConnected,
    string CalendarSourceStatus)
{
    public string MonthTitle => new DateTime(Year, Month, 1).ToString("MMMM yyyy");
}

/// <summary>Finds a video call link from the common meeting services, and nothing else.</summary>
public static class MeetingLink
{
    private static readonly System.Text.RegularExpressions.Regex Pattern = new(
        @"https://(?:[\w-]+\.)*(?:teams\.microsoft\.com|teams\.live\.com|zoom\.us|meet\.google\.com|webex\.com|whereby\.com)/[^\s<>""')\]]+",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static string? Find(params string?[] texts)
    {
        foreach (var text in texts)
        {
            if (string.IsNullOrEmpty(text)) continue;
            var match = Pattern.Match(text);
            if (match.Success) return match.Value;
        }
        return null;
    }
}
