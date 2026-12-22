using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class CalendarReliabilityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _eventsPath;

    public CalendarReliabilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"island-cal-rel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _eventsPath = Path.Combine(_tempDir, "calendar-events.json");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private sealed class StubWindowsCalendarProvider(
        WindowsCalendarAccessStatus initStatus,
        string initMsg,
        IReadOnlyList<CalendarEventItem>? events = null) : IWindowsCalendarProvider
    {
        public Task<(WindowsCalendarAccessStatus Status, string Message)> InitializeAsync()
            => Task.FromResult((initStatus, initMsg));

        public Task<WindowsCalendarQueryResult> QueryEventsAsync(DateOnly startDate, DateOnly endExclusiveDate)
            => Task.FromResult(new WindowsCalendarQueryResult(
                initStatus,
                events ?? Array.Empty<CalendarEventItem>(),
                initMsg));
    }

    [Fact]
    public async Task OpeningCalendar_AlwaysSelectsCurrentLocalToday_EvenAfterMidnightRollover()
    {
        var current = new DateTimeOffset(2026, 12, 18, 23, 55, 0, TimeSpan.FromHours(5.5));
        var tz = TimeZoneInfo.CreateCustomTimeZone("IST-Test", TimeSpan.FromHours(5.5), "IST", "IST");
        var cal = new CalendarService(_eventsPath, () => current, tz);

        Assert.Equal(new DateOnly(2026, 12, 18), cal.SelectedDate);

        // Add an event for Dec 19 while still on Dec 18
        var (ok, _, _) = cal.CreateEvent(new CalendarEventDraft(
            null, "TELL MOM", "", new DateOnly(2026, 12, 19),
            new TimeOnly(9, 0), new TimeOnly(22, 0), false, "", 15));
        Assert.True(ok);

        // User browsed back to Dec 18 before closing calendar
        cal.SelectDate(new DateOnly(2026, 12, 18));
        Assert.Equal(new DateOnly(2026, 12, 18), cal.SelectedDate);

        // Clock crosses midnight into Saturday Dec 19
        current = new DateTimeOffset(2026, 12, 19, 7, 54, 0, TimeSpan.FromHours(5.5));

        // Opening the calendar selects Dec 19 and displays Dec 19's event immediately
        cal.OnCalendarOpened();
        var snap = await cal.GetMonthSnapshotAsync();

        Assert.Equal(new DateOnly(2026, 12, 19), snap.Today);
        Assert.Equal(new DateOnly(2026, 12, 19), snap.SelectedDate);
        var cell19 = snap.Days.Single(d => d.Date == new DateOnly(2026, 12, 19));
        Assert.True(cell19.IsToday);
        Assert.True(cell19.IsSelected);
        Assert.True(cell19.HasEvents);
        Assert.Single(snap.SelectedDateEvents, e => e.Subject == "TELL MOM");

        var cell18 = snap.Days.Single(d => d.Date == new DateOnly(2026, 12, 18));
        Assert.False(cell18.IsToday);
        Assert.False(cell18.IsSelected);
    }

    [Fact]
    public async Task MidnightTransition_AdvancesSelectionWhenFollowingTodayWhileOpen()
    {
        var current = new DateTimeOffset(2026, 12, 18, 23, 59, 0, TimeSpan.Zero);
        var cal = new CalendarService(_eventsPath, () => current, TimeZoneInfo.Utc);

        cal.CreateEvent(new CalendarEventDraft(
            null, "Tomorrow Meeting", "", new DateOnly(2026, 12, 19),
            new TimeOnly(10, 0), new TimeOnly(11, 0), false, "Room 1", 10));

        // Follow Dec 18 (Today) before midnight
        cal.GoToToday();
        Assert.Equal(new DateOnly(2026, 12, 18), cal.SelectedDate);

        // Midnight occurs while calendar/app stays running
        current = new DateTimeOffset(2026, 12, 19, 0, 1, 0, TimeSpan.Zero);
        var snap = await cal.GetMonthSnapshotAsync();

        Assert.Equal(new DateOnly(2026, 12, 19), snap.Today);
        Assert.Equal(new DateOnly(2026, 12, 19), snap.SelectedDate);
        Assert.Single(snap.SelectedDateEvents, e => e.Subject == "Tomorrow Meeting");
    }

    [Fact]
    public async Task SelectDate_DistinguishesTodayFromSelected_AndUpdatesEventsList()
    {
        var current = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var cal = new CalendarService(_eventsPath, () => current, TimeZoneInfo.Utc);

        cal.CreateEvent(new CalendarEventDraft(
            null, "Today Standup", "", new DateOnly(2026, 12, 19),
            new TimeOnly(9, 0), new TimeOnly(9, 30), false, "", null));
        cal.CreateEvent(new CalendarEventDraft(
            null, "Sunday Prep", "", new DateOnly(2026, 12, 20),
            new TimeOnly(14, 0), new TimeOnly(15, 0), false, "", null));

        cal.SelectDate(new DateOnly(2026, 12, 20));
        var snap = await cal.GetMonthSnapshotAsync();

        Assert.Equal(new DateOnly(2026, 12, 20), snap.SelectedDate);
        Assert.True(snap.Days.Single(d => d.Date == new DateOnly(2026, 12, 19)).IsToday);
        Assert.False(snap.Days.Single(d => d.Date == new DateOnly(2026, 12, 19)).IsSelected);
        Assert.True(snap.Days.Single(d => d.Date == new DateOnly(2026, 12, 20)).IsSelected);
        Assert.Single(snap.SelectedDateEvents, e => e.Subject == "Sunday Prep");
    }

    [Fact]
    public async Task CreateEditDelete_PersistAcrossRestart_AndRejectsFailedDiskWrite()
    {
        var current = new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.FromHours(5.5));
        var tz = TimeZoneInfo.CreateCustomTimeZone("IST-Test", TimeSpan.FromHours(5.5), "IST", "IST");
        var cal1 = new CalendarService(_eventsPath, () => current, tz);

        int changedCount = 0;
        cal1.EventsChanged += (_, _) => changedCount++;

        var (ok, _, created) = cal1.CreateEvent(new CalendarEventDraft(
            null, "Release Verification", "Build + test", new DateOnly(2026, 12, 19),
            new TimeOnly(11, 0), new TimeOnly(12, 0), false, "Desk", 15));
        Assert.True(ok);
        Assert.Equal(1, changedCount);

        // Restart app (new instance reading persisted JSON)
        var cal2 = new CalendarService(_eventsPath, () => current, tz);
        var snapAfterRestart = await cal2.GetMonthSnapshotAsync();
        Assert.Single(snapAfterRestart.SelectedDateEvents, e => e.Id == created!.Id && e.Subject == "Release Verification");

        // Edit and verify immediate update
        var (updOk, _, updated) = cal2.UpdateEvent(new CalendarEventDraft(
            created!.Id, "Release Verification Final", "Done", new DateOnly(2026, 12, 19),
            new TimeOnly(15, 0), new TimeOnly(16, 0), false, "Desk", 5));
        Assert.True(updOk);
        var snapAfterEdit = await cal2.GetMonthSnapshotAsync();
        Assert.Single(snapAfterEdit.SelectedDateEvents, e => e.Subject == "Release Verification Final");

        // Delete and confirm removal across restart
        Assert.True(cal2.DeleteEvent(created.Id));
        var cal3 = new CalendarService(_eventsPath, () => current, tz);
        var snapAfterDelete = await cal3.GetMonthSnapshotAsync();
        Assert.Empty(snapAfterDelete.SelectedDateEvents);
        Assert.False(snapAfterDelete.Days.Single(d => d.Date == new DateOnly(2026, 12, 19)).HasEvents);

        // Persistence failure must fail honestly & roll back in-memory list (path pointing to an existing directory)
        var badDirPath = Path.Combine(_tempDir, "unwritable-dir-as-file");
        Directory.CreateDirectory(badDirPath);
        var brokenCal = new CalendarService(badDirPath, () => current, tz);
        var (badOk, badErr, badCreated) = brokenCal.CreateEvent(new CalendarEventDraft(
            null, "Should Not Claim Saved", "", new DateOnly(2026, 12, 19),
            new TimeOnly(9, 0), new TimeOnly(10, 0), false, "", null));
        Assert.False(badOk);
        Assert.Null(badCreated);
        Assert.Contains("Failed to save", badErr);
        Assert.Empty(brokenCal.GetAllLocalEvents());
    }

    [Fact]
    public async Task AllDayAndTimezoneBoundaries_NeverShiftEventDatesIntoAdjacentDays()
    {
        // Negative offset UTC-08:00 (where 23:30 Dec 19 local is Dec 20 07:30 UTC, and All-Day UTC 00:00 could otherwise shift backwards!)
        var pst = TimeZoneInfo.CreateCustomTimeZone("PST-Test", TimeSpan.FromHours(-8), "PST", "PST");
        var current = new DateTimeOffset(2026, 12, 19, 23, 30, 0, TimeSpan.FromHours(-8));

        var winAllDay = new CalendarEventItem(
            Id: "win-allday-19",
            Subject: "Company Holiday",
            StartTime: new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero),
            Duration: TimeSpan.FromHours(24),
            Location: "",
            IsAllDay: true,
            IsLocalEditable: false);

        var provider = new StubWindowsCalendarProvider(WindowsCalendarAccessStatus.Connected, "Local + Windows Calendar", new[] { winAllDay });
        var cal = new CalendarService(_eventsPath, () => current, pst, provider);
        await cal.InitializeWindowsCalendarAsync();

        cal.CreateEvent(new CalendarEventDraft(
            null, "Late Local Sync", "", new DateOnly(2026, 12, 19),
            new TimeOnly(23, 30), new TimeOnly(23, 55), false, "", null));
        cal.CreateEvent(new CalendarEventDraft(
            null, "Local All Day", "", new DateOnly(2026, 12, 19),
            TimeOnly.MinValue, new TimeOnly(23, 59), true, "", null));

        var snap19 = await cal.GetMonthSnapshotAsync();
        Assert.Equal(3, snap19.SelectedDateEvents.Count);
        // All-day events sort first, then chronological timed event
        Assert.True(snap19.SelectedDateEvents[0].IsAllDay);
        Assert.True(snap19.SelectedDateEvents[1].IsAllDay);
        Assert.Equal("Late Local Sync", snap19.SelectedDateEvents[2].Subject);
        Assert.True(snap19.WindowsCalendarConnected);
        Assert.Equal("Local + Windows Calendar", snap19.CalendarSourceStatus);

        // Dec 18 & Dec 20 must NOT erroneously inherit Dec 19 events
        cal.SelectDate(new DateOnly(2026, 12, 18));
        Assert.Empty((await cal.GetMonthSnapshotAsync()).SelectedDateEvents);
        cal.SelectDate(new DateOnly(2026, 12, 20));
        Assert.Empty((await cal.GetMonthSnapshotAsync()).SelectedDateEvents);
    }

    [Fact]
    public async Task MissingWindowsCalendarPermissions_ReportsHonestStatusWithoutBreakingLocalEvents()
    {
        var current = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);
        var deniedProvider = new StubWindowsCalendarProvider(WindowsCalendarAccessStatus.PermissionDenied, "Local · Win permission denied");
        var cal = new CalendarService(_eventsPath, () => current, TimeZoneInfo.Utc, deniedProvider);
        await cal.InitializeWindowsCalendarAsync();

        cal.CreateEvent(new CalendarEventDraft(
            null, "Local Event Still Works", "", new DateOnly(2026, 12, 19),
            new TimeOnly(12, 0), new TimeOnly(13, 0), false, "", null));

        var snap = await cal.GetMonthSnapshotAsync();
        Assert.False(snap.WindowsCalendarConnected);
        Assert.Equal(WindowsCalendarAccessStatus.PermissionDenied, cal.WindowsAccessStatus);
        Assert.Equal("Local · Win permission denied", snap.CalendarSourceStatus);
        Assert.Single(snap.SelectedDateEvents, e => e.Subject == "Local Event Still Works");
    }
}
