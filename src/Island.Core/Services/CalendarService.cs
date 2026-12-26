using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Island.Core.Models;
using Windows.ApplicationModel.Appointments;

namespace Island.Core.Services;

public enum WindowsCalendarAccessStatus
{
    NotInitialized = 0,
    Connected = 1,
    PermissionDenied = 2,
    Unavailable = 3,
    SyncError = 4
}

public sealed record WindowsCalendarQueryResult(
    WindowsCalendarAccessStatus AccessStatus,
    IReadOnlyList<CalendarEventItem> Events,
    string DetailMessage);

public interface IWindowsCalendarProvider
{
    Task<(WindowsCalendarAccessStatus Status, string Message)> InitializeAsync();
    Task<WindowsCalendarQueryResult> QueryEventsAsync(DateOnly startDate, DateOnly endExclusiveDate);
}

internal sealed class WinRtWindowsCalendarProvider : IWindowsCalendarProvider
{
    private AppointmentStore? _appointmentStore;

    public async Task<(WindowsCalendarAccessStatus Status, string Message)> InitializeAsync()
    {
        try
        {
            var task = AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly).AsTask();
            var completed = await Task.WhenAny(task, Task.Delay(1500)).ConfigureAwait(false);
            if (completed == task)
            {
                _appointmentStore = await task.ConfigureAwait(false);
                if (_appointmentStore is not null)
                    return (WindowsCalendarAccessStatus.Connected, "Local + Windows Calendar");
            }
            return (WindowsCalendarAccessStatus.Unavailable, "Local · Win store unavailable");
        }
        catch (UnauthorizedAccessException)
        {
            return (WindowsCalendarAccessStatus.PermissionDenied, "Local · Win permission denied");
        }
        catch (COMException cex) when ((uint)cex.HResult == 0x80070005)
        {
            return (WindowsCalendarAccessStatus.PermissionDenied, "Local · Win permission denied");
        }
        catch (Exception ex)
        {
            AppLogger.Info($"Windows Calendar API not accessible ({ex.GetType().Name}); using local calendar store.");
            return (WindowsCalendarAccessStatus.Unavailable, "Local · Win unavailable");
        }
    }

    public async Task<WindowsCalendarQueryResult> QueryEventsAsync(DateOnly startDate, DateOnly endExclusiveDate)
    {
        if (_appointmentStore is null)
            return new(WindowsCalendarAccessStatus.Unavailable, Array.Empty<CalendarEventItem>(), "Windows store unavailable");

        try
        {
            // Expand query range +/- 1 day in UTC-safe envelope so All-Day & timezone-offset appointments are never clipped
            var queryStart = new DateTimeOffset(startDate.AddDays(-1).ToDateTime(TimeOnly.MinValue));
            var length = endExclusiveDate.AddDays(1).ToDateTime(TimeOnly.MinValue) - startDate.AddDays(-1).ToDateTime(TimeOnly.MinValue);

            var options = new FindAppointmentsOptions { MaxCount = 100 };
            options.FetchProperties.Add(AppointmentProperties.Subject);
            options.FetchProperties.Add(AppointmentProperties.StartTime);
            options.FetchProperties.Add(AppointmentProperties.Duration);
            options.FetchProperties.Add(AppointmentProperties.Location);
            options.FetchProperties.Add(AppointmentProperties.AllDay);
            options.FetchProperties.Add(AppointmentProperties.Reminder);
            options.FetchProperties.Add(AppointmentProperties.OnlineMeetingLink);
            options.FetchProperties.Add(AppointmentProperties.Details);

            var appointments = await _appointmentStore
                .FindAppointmentsAsync(queryStart, length, options)
                .AsTask()
                .ConfigureAwait(false);

            var list = new List<CalendarEventItem>(appointments.Count);
            foreach (var appt in appointments)
            {
                list.Add(new CalendarEventItem(
                    Id: appt.LocalId ?? Guid.NewGuid().ToString("N"),
                    Subject: string.IsNullOrWhiteSpace(appt.Subject) ? "(No Title)" : appt.Subject,
                    StartTime: appt.StartTime,
                    Duration: appt.Duration,
                    Location: appt.Location ?? string.Empty,
                    IsAllDay: appt.AllDay,
                    ReminderMinutesBefore: appt.Reminder.HasValue ? (int)appt.Reminder.Value.TotalMinutes : null,
                    IsLocalEditable: false,
                    JoinUrl: MeetingLink.Find(appt.OnlineMeetingLink, appt.Location, appt.Details)));
            }

            return new(WindowsCalendarAccessStatus.Connected, list, "Connected");
        }
        catch (UnauthorizedAccessException)
        {
            return new(WindowsCalendarAccessStatus.PermissionDenied, Array.Empty<CalendarEventItem>(), "Windows permission denied");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed querying Windows calendar events: {ex.Message}");
            return new(WindowsCalendarAccessStatus.SyncError, Array.Empty<CalendarEventItem>(), ex.Message);
        }
    }
}

public sealed class CalendarService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _sync = new();
    private readonly List<LocalCalendarEventRecord> _localEvents = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _localTimeZone;
    private readonly IWindowsCalendarProvider _windowsProvider;

    private bool _storeProbeAttempted;
    private bool _windowsCalendarAvailable;
    private WindowsCalendarAccessStatus _windowsStatus = WindowsCalendarAccessStatus.NotInitialized;
    private string _statusMessage = "Local Calendar";
    private DateOnly _lastObservedToday;

    public string LocalEventsFilePath { get; }
    public int DisplayYear { get; private set; }
    public int DisplayMonth { get; private set; }
    public DateOnly SelectedDate { get; private set; }
    public WindowsCalendarAccessStatus WindowsAccessStatus => _windowsStatus;

    public event EventHandler? EventsChanged;

    public CalendarService(
        string? customLocalEventsPath = null,
        Func<DateTimeOffset>? clock = null,
        TimeZoneInfo? localTimeZone = null,
        IWindowsCalendarProvider? windowsProvider = null)
    {
        LocalEventsFilePath = string.IsNullOrWhiteSpace(customLocalEventsPath)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ISLAND",
                "calendar-events.json")
            : customLocalEventsPath;

        _clock = clock ?? (() => DateTimeOffset.Now);
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
        _windowsProvider = windowsProvider ?? new WinRtWindowsCalendarProvider();

        var today = GetLocalToday();
        _lastObservedToday = today;
        DisplayYear = today.Year;
        DisplayMonth = today.Month;
        SelectedDate = today;

        LoadLocalEvents();
    }

    public DateOnly GetLocalToday()
    {
        var nowLocal = TimeZoneInfo.ConvertTime(_clock(), _localTimeZone);
        return DateOnly.FromDateTime(nowLocal.DateTime);
    }

    public async Task InitializeWindowsCalendarAsync()
    {
        if (_storeProbeAttempted)
            return;

        _storeProbeAttempted = true;
        var (status, msg) = await _windowsProvider.InitializeAsync().ConfigureAwait(false);
        _windowsStatus = status;
        _windowsCalendarAvailable = status == WindowsCalendarAccessStatus.Connected;
        _statusMessage = msg;
        if (_windowsCalendarAvailable)
            AppLogger.Info("Windows AppointmentStore connected.");
        else
            AppLogger.Info($"Windows Calendar status: {msg}");
    }

    /// <summary>
    /// Ensures opening the calendar selects the real current local date.
    /// </summary>
    public void OnCalendarOpened()
    {
        GoToToday();
    }

    /// <summary>
    /// Advances SelectedDate &amp; DisplayMonth if midnight passed while the user had Today selected.
    /// </summary>
    public bool SyncMidnightTransition()
    {
        var today = GetLocalToday();
        if (today == _lastObservedToday)
            return false;

        bool wasFollowingToday = SelectedDate == _lastObservedToday;
        _lastObservedToday = today;

        if (wasFollowingToday)
        {
            SelectedDate = today;
            DisplayYear = today.Year;
            DisplayMonth = today.Month;
        }
        return true;
    }

    public void NavigateMonth(int deltaMonths)
    {
        var first = new DateOnly(DisplayYear, DisplayMonth, 1).AddMonths(deltaMonths);
        DisplayYear = first.Year;
        DisplayMonth = first.Month;
    }

    public void GoToToday()
    {
        var today = GetLocalToday();
        _lastObservedToday = today;
        DisplayYear = today.Year;
        DisplayMonth = today.Month;
        SelectedDate = today;
    }

    public void SelectDate(DateOnly date)
    {
        SelectedDate = date;
        if (date.Year != DisplayYear || date.Month != DisplayMonth)
        {
            DisplayYear = date.Year;
            DisplayMonth = date.Month;
        }
    }

    public static (bool IsValid, string ErrorMessage) ValidateDraft(CalendarEventDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Title))
            return (false, "Please enter an event title.");

        if (draft.Title.Trim().Length > 120)
            return (false, "Event title must be 120 characters or fewer.");

        if (draft.Date.Year is < 1970 or > 2100)
            return (false, "Event date must be between 1970 and 2100.");

        if (!draft.IsAllDay && draft.EndTime <= draft.StartTime && !CrossesMidnight(draft.StartTime, draft.EndTime))
            return (false, "End time must be after start time.");

        if (draft.ReminderMinutesBefore.HasValue && draft.ReminderMinutesBefore.Value < 0)
            return (false, "Reminder offset cannot be negative.");

        return (true, string.Empty);
    }

    public (bool Success, string Error, CalendarEventItem? Created) CreateEvent(CalendarEventDraft draft)
    {
        var (ok, err) = ValidateDraft(draft);
        if (!ok)
            return (false, err, null);

        var nowUtc = _clock().ToUniversalTime();
        var record = new LocalCalendarEventRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = draft.Title.Trim(),
            Description = draft.Description?.Trim() ?? string.Empty,
            Date = draft.Date,
            StartTime = draft.IsAllDay ? TimeOnly.MinValue : draft.StartTime,
            EndTime = draft.IsAllDay ? new TimeOnly(23, 59) : draft.EndTime,
            IsAllDay = draft.IsAllDay,
            Location = draft.Location?.Trim() ?? string.Empty,
            ReminderMinutesBefore = draft.ReminderMinutesBefore,
            ReminderDispatched = false,
            CreatedUtc = nowUtc,
            UpdatedUtc = nowUtc
        };

        lock (_sync)
        {
            _localEvents.Add(record);
            var (saved, saveErr) = SaveLocalEventsLocked();
            if (!saved)
            {
                _localEvents.Remove(record);
                return (false, $"Failed to save event: {saveErr}", null);
            }
        }

        SelectedDate = record.Date;
        DisplayYear = record.Date.Year;
        DisplayMonth = record.Date.Month;
        EventsChanged?.Invoke(this, EventArgs.Empty);
        return (true, string.Empty, ToCalendarEventItem(record));
    }

    public (bool Success, string Error, CalendarEventItem? Updated) UpdateEvent(CalendarEventDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.ExistingId))
            return (false, "Missing event identifier.", null);

        var (ok, err) = ValidateDraft(draft);
        if (!ok)
            return (false, err, null);

        LocalCalendarEventRecord? updatedRecord;
        lock (_sync)
        {
            int idx = _localEvents.FindIndex(e => string.Equals(e.Id, draft.ExistingId, StringComparison.Ordinal));
            if (idx < 0)
                return (false, "Event not found.", null);

            var existing = _localEvents[idx];
            var snapshot = new LocalCalendarEventRecord
            {
                Id = existing.Id,
                Title = existing.Title,
                Description = existing.Description,
                Date = existing.Date,
                StartTime = existing.StartTime,
                EndTime = existing.EndTime,
                IsAllDay = existing.IsAllDay,
                Location = existing.Location,
                ReminderMinutesBefore = existing.ReminderMinutesBefore,
                ReminderDispatched = existing.ReminderDispatched,
                CreatedUtc = existing.CreatedUtc,
                UpdatedUtc = existing.UpdatedUtc
            };

            existing.Title = draft.Title.Trim();
            existing.Description = draft.Description?.Trim() ?? string.Empty;
            existing.Date = draft.Date;
            existing.StartTime = draft.IsAllDay ? TimeOnly.MinValue : draft.StartTime;
            existing.EndTime = draft.IsAllDay ? new TimeOnly(23, 59) : draft.EndTime;
            existing.IsAllDay = draft.IsAllDay;
            existing.Location = draft.Location?.Trim() ?? string.Empty;
            existing.ReminderMinutesBefore = draft.ReminderMinutesBefore;
            existing.ReminderDispatched = false;
            existing.UpdatedUtc = _clock().ToUniversalTime();

            var (saved, saveErr) = SaveLocalEventsLocked();
            if (!saved)
            {
                _localEvents[idx] = snapshot;
                return (false, $"Failed to update event: {saveErr}", null);
            }
            updatedRecord = existing;
        }

        SelectedDate = updatedRecord.Date;
        DisplayYear = updatedRecord.Date.Year;
        DisplayMonth = updatedRecord.Date.Month;
        EventsChanged?.Invoke(this, EventArgs.Empty);
        return (true, string.Empty, ToCalendarEventItem(updatedRecord));
    }

    public bool DeleteEvent(string eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
            return false;

        bool removed;
        lock (_sync)
        {
            var removedItems = _localEvents.Where(e => string.Equals(e.Id, eventId, StringComparison.Ordinal)).ToList();
            if (removedItems.Count == 0)
                return false;

            _localEvents.RemoveAll(e => string.Equals(e.Id, eventId, StringComparison.Ordinal));
            var (saved, _) = SaveLocalEventsLocked();
            if (!saved)
            {
                _localEvents.AddRange(removedItems);
                return false;
            }
            removed = true;
        }

        if (removed)
            EventsChanged?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    public LocalCalendarEventRecord? GetLocalEventRecord(string eventId)
    {
        lock (_sync)
        {
            var r = _localEvents.FirstOrDefault(e => string.Equals(e.Id, eventId, StringComparison.Ordinal));
            if (r is null) return null;
            return new LocalCalendarEventRecord
            {
                Id = r.Id,
                Title = r.Title,
                Description = r.Description,
                Date = r.Date,
                StartTime = r.StartTime,
                EndTime = r.EndTime,
                IsAllDay = r.IsAllDay,
                Location = r.Location,
                ReminderMinutesBefore = r.ReminderMinutesBefore,
                ReminderDispatched = r.ReminderDispatched,
                CreatedUtc = r.CreatedUtc,
                UpdatedUtc = r.UpdatedUtc
            };
        }
    }

    public IReadOnlyList<CalendarEventItem> GetAllLocalEvents()
    {
        lock (_sync)
            return _localEvents.Select(ToCalendarEventItem).OrderByDescending(e => e.IsAllDay).ThenBy(e => e.StartTime).ToList();
    }

    private IReadOnlyList<CalendarEventItem> _upcomingWindows = Array.Empty<CalendarEventItem>();
    private readonly HashSet<string> _remindedWindows = new(StringComparer.Ordinal);
    private DateTimeOffset _windowsRefreshedAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Re-reads the next week of Windows calendar events, at most once every five minutes.
    /// </summary>
    public async Task RefreshUpcomingWindowsEventsAsync()
    {
        var now = _clock();
        lock (_sync)
        {
            if (!_windowsCalendarAvailable || now - _windowsRefreshedAt < TimeSpan.FromMinutes(5))
                return;
            _windowsRefreshedAt = now;
        }

        var today = GetLocalToday();
        var result = await _windowsProvider.QueryEventsAsync(today, today.AddDays(8)).ConfigureAwait(false);
        if (result.AccessStatus != WindowsCalendarAccessStatus.Connected)
            return;
        lock (_sync)
            _upcomingWindows = result.Events.ToList();
    }

    /// <summary>ISLAND events plus the cached Windows calendar events.</summary>
    public IReadOnlyList<CalendarEventItem> GetUpcomingEvents()
    {
        lock (_sync)
            return _localEvents.Select(ToCalendarEventItem).Concat(_upcomingWindows).ToList();
    }

    public IReadOnlyList<CalendarEventItem> ConsumeDueReminders(DateTimeOffset nowLocal)
    {
        SyncMidnightTransition();
        var due = new List<CalendarEventItem>();
        bool changed = false;

        lock (_sync)
        {
            var nowConverted = TimeZoneInfo.ConvertTime(nowLocal, _localTimeZone);
            foreach (var rec in _localEvents)
            {
                if (!rec.ReminderMinutesBefore.HasValue || rec.ReminderDispatched)
                    continue;

                var startLocal = ToLocalDateTimeOffset(rec.Date, rec.IsAllDay ? TimeOnly.MinValue : rec.StartTime);
                var triggerAt = startLocal.AddMinutes(-rec.ReminderMinutesBefore.Value);

                if (nowConverted >= triggerAt && nowConverted <= startLocal.AddHours(2))
                {
                    rec.ReminderDispatched = true;
                    changed = true;
                    due.Add(ToCalendarEventItem(rec));
                }
            }

            if (changed)
                SaveLocalEventsLocked();

            foreach (var ev in _upcomingWindows)
            {
                if (!ev.ReminderMinutesBefore.HasValue)
                    continue;

                var triggerAt = ev.StartTime.AddMinutes(-ev.ReminderMinutesBefore.Value);
                // The short late window stops a restart from repeating old reminders.
                if (nowConverted >= triggerAt && nowConverted <= ev.StartTime.AddMinutes(10) &&
                    _remindedWindows.Add($"{ev.Id}|{ev.StartTime.UtcTicks}"))
                {
                    due.Add(ev);
                }
            }
        }

        return due;
    }

    public async Task<CalendarMonthSnapshot> GetMonthSnapshotAsync()
    {
        SyncMidnightTransition();
        var today = GetLocalToday();
        var monthStart = new DateOnly(DisplayYear, DisplayMonth, 1);
        int leadingOffset = ((int)monthStart.DayOfWeek + 6) % 7;
        var gridStart = monthStart.AddDays(-leadingOffset);
        var gridEndInclusive = gridStart.AddDays(41);

        var rangeStart = gridStart <= SelectedDate ? gridStart : SelectedDate;
        var rangeEndInclusive = gridEndInclusive >= SelectedDate ? gridEndInclusive : SelectedDate;

        var combinedEvents = new List<CalendarEventItem>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        lock (_sync)
        {
            foreach (var rec in _localEvents)
            {
                if ((rec.Date >= gridStart && rec.Date <= gridEndInclusive) || rec.Date == SelectedDate)
                {
                    var item = ToCalendarEventItem(rec);
                    combinedEvents.Add(item);
                    seenIds.Add(item.Id);
                }
            }
        }

        if (_windowsCalendarAvailable)
        {
            var winResult = await _windowsProvider.QueryEventsAsync(rangeStart, rangeEndInclusive.AddDays(1)).ConfigureAwait(false);
            if (winResult.AccessStatus == WindowsCalendarAccessStatus.Connected)
            {
                _statusMessage = "Local + Windows Calendar";
                foreach (var we in winResult.Events)
                {
                    if (seenIds.Add(we.Id))
                        combinedEvents.Add(we);
                }
            }
            else
            {
                _windowsStatus = winResult.AccessStatus;
                _statusMessage = winResult.AccessStatus == WindowsCalendarAccessStatus.PermissionDenied
                    ? "Local · Win permission denied"
                    : "Local · Win sync unavailable";
            }
        }

        var eventDates = new HashSet<DateOnly>();
        for (int i = 0; i < 42; i++)
        {
            var d = gridStart.AddDays(i);
            if (combinedEvents.Any(ev => EventOccursOnDate(ev, d)))
                eventDates.Add(d);
        }

        var cells = new List<CalendarDayCell>(42);
        for (int i = 0; i < 42; i++)
        {
            var d = gridStart.AddDays(i);
            cells.Add(new CalendarDayCell(
                Date: d,
                IsCurrentMonth: d.Year == DisplayYear && d.Month == DisplayMonth,
                IsToday: d == today,
                IsSelected: d == SelectedDate,
                HasEvents: eventDates.Contains(d)));
        }

        var selectedEvents = combinedEvents
            .Where(e => EventOccursOnDate(e, SelectedDate))
            .OrderByDescending(e => e.IsAllDay)
            .ThenBy(e => e.StartTime)
            .ThenBy(e => e.Subject, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new CalendarMonthSnapshot(
            Year: DisplayYear,
            Month: DisplayMonth,
            Today: today,
            SelectedDate: SelectedDate,
            Days: cells,
            SelectedDateEvents: selectedEvents,
            WindowsCalendarConnected: _windowsCalendarAvailable,
            CalendarSourceStatus: _statusMessage);
    }

    private bool EventOccursOnDate(CalendarEventItem ev, DateOnly date)
    {
        // Authoritative local DateOnly check so DST/timezone boundaries never shift local ISLAND events
        if (ev.EventDate.HasValue)
            return ev.EventDate.Value == date;

        if (ev.IsAllDay)
        {
            // Date-only All-Day events encoded at 00:00 UTC or local midnight keep calendar day intact without offset shift
            var baseDate = ev.StartTime.TimeOfDay == TimeSpan.Zero
                ? DateOnly.FromDateTime(ev.StartTime.Date)
                : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(ev.StartTime, _localTimeZone).DateTime);
            int spanDays = Math.Max(1, (int)Math.Ceiling(ev.Duration.TotalHours / 24.0));
            return date >= baseDate && date < baseDate.AddDays(spanDays);
        }

        var localStart = TimeZoneInfo.ConvertTime(ev.StartTime, _localTimeZone);
        var localEnd = TimeZoneInfo.ConvertTime(ev.EndTime, _localTimeZone);
        var dayStart = ToLocalDateTimeOffset(date, TimeOnly.MinValue);
        var dayEnd = ToLocalDateTimeOffset(date.AddDays(1), TimeOnly.MinValue);

        if (localEnd <= localStart)
            return DateOnly.FromDateTime(localStart.DateTime) == date;

        return localStart < dayEnd && localEnd > dayStart;
    }

    private DateTimeOffset ToLocalDateTimeOffset(DateOnly date, TimeOnly time)
    {
        var dt = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        var offset = _localTimeZone.GetUtcOffset(dt);
        return new DateTimeOffset(dt, offset);
    }

    // An evening start with a morning end is an overnight event; 14:00 to 13:00 is a typo.
    private static bool CrossesMidnight(TimeOnly start, TimeOnly end)
        => start.Hour >= 18 && end.Hour < 12;

    private CalendarEventItem ToCalendarEventItem(LocalCalendarEventRecord rec)
    {
        var startOffset = ToLocalDateTimeOffset(rec.Date, rec.IsAllDay ? TimeOnly.MinValue : rec.StartTime);
        var duration = rec.IsAllDay
            ? TimeSpan.FromHours(24)
            : (rec.EndTime.ToTimeSpan() - rec.StartTime.ToTimeSpan());
        if (!rec.IsAllDay && CrossesMidnight(rec.StartTime, rec.EndTime))
            duration += TimeSpan.FromHours(24);
        if (duration <= TimeSpan.Zero)
            duration = TimeSpan.FromMinutes(30);

        return new CalendarEventItem(
            Id: rec.Id,
            Subject: rec.Title,
            StartTime: startOffset,
            Duration: duration,
            Location: rec.Location,
            IsAllDay: rec.IsAllDay,
            Description: rec.Description,
            ReminderMinutesBefore: rec.ReminderMinutesBefore,
            IsLocalEditable: true,
            EventDate: rec.Date);
    }

    private void LoadLocalEvents()
    {
        try
        {
            if (File.Exists(LocalEventsFilePath))
            {
                var json = File.ReadAllText(LocalEventsFilePath);
                var items = JsonSerializer.Deserialize<List<LocalCalendarEventRecord>>(json, JsonOptions);
                if (items is not null)
                {
                    lock (_sync)
                    {
                        _localEvents.Clear();
                        _localEvents.AddRange(items);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed loading local calendar events: {ex.Message}");
            Island.Core.Utilities.DamagedFile.Preserve(LocalEventsFilePath);
        }
    }

    private (bool Saved, string Error) SaveLocalEventsLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(LocalEventsFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmp = LocalEventsFilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_localEvents, JsonOptions));
            File.Move(tmp, LocalEventsFilePath, overwrite: true);
            return (true, string.Empty);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed saving local calendar events to {LocalEventsFilePath}.", ex);
            return (false, ex.Message);
        }
    }
}
