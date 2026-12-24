using System.Text.Json;
using System.Text.Json.Serialization;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.Core.Companion;

public enum TaskPriorityLevel
{
    Low = 0,
    Normal = 1,
    High = 2
}

public enum CompanionRecurrence
{
    None = 0,
    Daily = 1,
    Weekdays = 2,
    Weekly = 3,
    Monthly = 4
}

public sealed class CompanionTaskItem
{
    public string TaskId { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public TaskPriorityLevel Priority { get; set; } = TaskPriorityLevel.Normal;
    public DateOnly? DueDate { get; set; }
    public string Category { get; set; } = "General";
    public CompanionRecurrence Recurrence { get; set; } = CompanionRecurrence.None;
    public bool IsCompleted { get; set; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedUtc { get; set; }
}

public sealed class NoteChecklistEntry
{
    public string Text { get; set; } = string.Empty;
    public bool Done { get; set; }
}

public sealed class CompanionNoteItem
{
    public string NoteId { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = string.Empty;
    public string Body { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();
    public List<NoteChecklistEntry> Checklist { get; set; } = new();
    public bool IsPinned { get; set; }
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class CompanionReminderItem
{
    public string ReminderId { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset TriggerUtc { get; set; } = DateTimeOffset.UtcNow.AddHours(1);
    public CompanionRecurrence Recurrence { get; set; } = CompanionRecurrence.None;
    public bool IsCompleted { get; set; }
    public bool IsDismissed { get; set; }
    public DateTimeOffset? SnoozedUntilUtc { get; set; }
    public DateTimeOffset? LastFiredUtc { get; set; }

    [JsonIgnore]
    public DateTimeOffset EffectiveDueUtc => SnoozedUntilUtc ?? TriggerUtc;
}

public sealed record DailyBriefingSummary(
    string Greeting,
    string FormattedDate,
    WeatherSnapshot? Weather,
    IReadOnlyList<CalendarEventItem> TodayEvents,
    IReadOnlyList<CompanionTaskItem> TodayTasks,
    IReadOnlyList<CompanionReminderItem> UpcomingReminders,
    LiveActivitySnapshot FocusSnapshot,
    bool IsDismissedToday);

public sealed record WorldClockEntry(
    string TimeZoneId,
    string DisplayName,
    DateTimeOffset LocalTime,
    string OffsetLabel);

/// <summary>
/// Local-first Daily Companion engine providing atomic JSON persistence for Tasks,
/// Notes & Quick Capture, Reminders (with recurring catch-up after sleep/restart),
/// Daily Briefing synthesis, and World Clocks / Stopwatch.
/// </summary>
public sealed class DailyCompanionService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed class CompanionStore
    {
        public List<CompanionTaskItem> Tasks { get; set; } = new();
        public List<CompanionNoteItem> Notes { get; set; } = new();
        public List<CompanionReminderItem> Reminders { get; set; } = new();
        public DateOnly? DismissedBriefingDate { get; set; }
    }

    private readonly string _storePath;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _sync = new();
    private CompanionStore _store = new();

    public event EventHandler? DataChanged;
    public event EventHandler<CompanionReminderItem>? ReminderDue;

    public DailyCompanionService(string? customStorePath = null, Func<DateTimeOffset>? clock = null)
    {
        _storePath = string.IsNullOrWhiteSpace(customStorePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "companion-data.json")
            : customStorePath;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        LoadInternal();
    }

    public string StoreFilePath => _storePath;

    // ─── TASKS ──────────────────────────────────────────────────────────────────────────────

    public IReadOnlyList<CompanionTaskItem> QueryTasks(bool includeCompleted = true, string? search = null, string? category = null, bool todayOnly = false)
    {
        var today = DateOnly.FromDateTime(_clock().LocalDateTime);
        lock (_sync)
        {
            IEnumerable<CompanionTaskItem> q = _store.Tasks;
            if (!includeCompleted) q = q.Where(t => !t.IsCompleted);
            if (!string.IsNullOrWhiteSpace(category))
                q = q.Where(t => string.Equals(t.Category, category.Trim(), StringComparison.OrdinalIgnoreCase));
            if (todayOnly)
                q = q.Where(t => t.DueDate.HasValue && t.DueDate.Value <= today);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                q = q.Where(t => t.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                 t.Notes.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                 t.Category.Contains(term, StringComparison.OrdinalIgnoreCase));
            }
            return q.OrderBy(t => t.IsCompleted)
                    .ThenByDescending(t => t.Priority)
                    .ThenBy(t => t.DueDate ?? DateOnly.MaxValue)
                    .ThenByDescending(t => t.CreatedUtc)
                    .ToList();
        }
    }

    public CompanionTaskItem AddTask(
        string title,
        TaskPriorityLevel priority = TaskPriorityLevel.Normal,
        DateOnly? dueDate = null,
        string category = "General",
        CompanionRecurrence recurrence = CompanionRecurrence.None,
        string notes = "")
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Task title cannot be empty.", nameof(title));

        var item = new CompanionTaskItem
        {
            Title = title.Trim(),
            Priority = priority,
            DueDate = dueDate,
            Category = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim(),
            Recurrence = recurrence,
            Notes = notes?.Trim() ?? string.Empty,
            CreatedUtc = _clock()
        };

        lock (_sync)
        {
            _store.Tasks.Insert(0, item);
            SaveInternalLocked();
        }
        DataChanged?.Invoke(this, EventArgs.Empty);
        return item;
    }

    public bool UpdateTask(string taskId, string title, TaskPriorityLevel priority, DateOnly? dueDate, string category, CompanionRecurrence recurrence, string notes = "")
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;

        bool updated = false;
        lock (_sync)
        {
            var t = _store.Tasks.FirstOrDefault(x => x.TaskId == taskId);
            if (t is not null)
            {
                t.Title = title.Trim();
                t.Priority = priority;
                t.DueDate = dueDate;
                t.Category = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim();
                t.Recurrence = recurrence;
                t.Notes = notes?.Trim() ?? string.Empty;
                SaveInternalLocked();
                updated = true;
            }
        }
        if (updated) DataChanged?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public bool ToggleTaskCompleted(string taskId)
    {
        bool changed = false;
        var now = _clock();
        lock (_sync)
        {
            var t = _store.Tasks.FirstOrDefault(x => x.TaskId == taskId);
            if (t is not null)
            {
                t.IsCompleted = !t.IsCompleted;
                t.CompletedUtc = t.IsCompleted ? now : null;

                // Spawn next occurrence automatically when completing a recurring task
                if (t.IsCompleted && t.Recurrence != CompanionRecurrence.None)
                {
                    var baseDate = t.DueDate ?? DateOnly.FromDateTime(now.LocalDateTime);
                    var nextDate = AdvanceDate(baseDate, t.Recurrence);
                    bool alreadyThere = _store.Tasks.Any(x => x != t && x.Recurrence == t.Recurrence &&
                        x.DueDate == nextDate && string.Equals(x.Title, t.Title, StringComparison.Ordinal));
                    if (!alreadyThere) _store.Tasks.Add(new CompanionTaskItem
                    {
                        Title = t.Title,
                        Notes = t.Notes,
                        Priority = t.Priority,
                        DueDate = nextDate,
                        Category = t.Category,
                        Recurrence = t.Recurrence,
                        CreatedUtc = now
                    });
                }

                SaveInternalLocked();
                changed = true;
            }
        }
        if (changed) DataChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public bool DeleteTask(string taskId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _store.Tasks.RemoveAll(x => x.TaskId == taskId) > 0;
            if (removed) SaveInternalLocked();
        }
        if (removed) DataChanged?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    // ─── NOTES & QUICK CAPTURE ──────────────────────────────────────────────────────────────

    public IReadOnlyList<CompanionNoteItem> QueryNotes(string? search = null)
    {
        lock (_sync)
        {
            IEnumerable<CompanionNoteItem> q = _store.Notes;
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                q = q.Where(n => n.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                 n.Body.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                                 n.Tags.Any(tg => tg.Contains(term, StringComparison.OrdinalIgnoreCase)));
            }
            return q.OrderByDescending(n => n.IsPinned)
                    .ThenByDescending(n => n.UpdatedUtc)
                    .ToList();
        }
    }

    public CompanionNoteItem UpsertNote(string? noteId, string title, string body, bool pinned = false, IEnumerable<string>? tags = null)
    {
        var now = _clock();
        CompanionNoteItem result;
        lock (_sync)
        {
            var existing = string.IsNullOrWhiteSpace(noteId)
                ? null
                : _store.Notes.FirstOrDefault(n => n.NoteId == noteId);

            if (existing is null)
            {
                result = new CompanionNoteItem
                {
                    Title = string.IsNullOrWhiteSpace(title) ? DeriveNoteTitle(body) : title.Trim(),
                    Body = body ?? string.Empty,
                    IsPinned = pinned,
                    Tags = tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList() ?? new(),
                    CreatedUtc = now,
                    UpdatedUtc = now
                };
                _store.Notes.Insert(0, result);
            }
            else
            {
                existing.Title = string.IsNullOrWhiteSpace(title) ? DeriveNoteTitle(body) : title.Trim();
                existing.Body = body ?? string.Empty;
                existing.IsPinned = pinned;
                if (tags is not null)
                    existing.Tags = tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).ToList();
                existing.UpdatedUtc = now;
                result = existing;
            }
            SaveInternalLocked();
        }
        DataChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public bool ToggleNotePin(string noteId)
    {
        bool changed = false;
        lock (_sync)
        {
            var n = _store.Notes.FirstOrDefault(x => x.NoteId == noteId);
            if (n is not null)
            {
                n.IsPinned = !n.IsPinned;
                n.UpdatedUtc = _clock();
                SaveInternalLocked();
                changed = true;
            }
        }
        if (changed) DataChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public bool DeleteNote(string noteId)
    {
        bool removed;
        lock (_sync)
        {
            removed = _store.Notes.RemoveAll(x => x.NoteId == noteId) > 0;
            if (removed) SaveInternalLocked();
        }
        if (removed) DataChanged?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    // ─── REMINDERS ──────────────────────────────────────────────────────────────────────────

    public IReadOnlyList<CompanionReminderItem> GetReminders(bool includeCompleted = false)
    {
        lock (_sync)
        {
            return _store.Reminders
                .Where(r => includeCompleted || (!r.IsCompleted && !r.IsDismissed))
                .OrderBy(r => r.IsCompleted || r.IsDismissed)
                .ThenBy(r => r.EffectiveDueUtc)
                .ToList();
        }
    }

    public CompanionReminderItem AddReminder(string title, DateTimeOffset triggerUtc, CompanionRecurrence recurrence = CompanionRecurrence.None)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Reminder title cannot be empty.", nameof(title));

        var r = new CompanionReminderItem
        {
            Title = title.Trim(),
            TriggerUtc = triggerUtc,
            Recurrence = recurrence
        };
        lock (_sync)
        {
            _store.Reminders.Add(r);
            SaveInternalLocked();
        }
        DataChanged?.Invoke(this, EventArgs.Empty);
        return r;
    }

    public IReadOnlyList<CompanionReminderItem> EvaluateDueReminders(DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? _clock();
        var newlyDue = new List<CompanionReminderItem>();

        lock (_sync)
        {
            bool dirty = false;
            foreach (var r in _store.Reminders)
            {
                if (r.IsCompleted || r.IsDismissed)
                    continue;
                if (r.EffectiveDueUtc > now)
                    continue;
                // Alert once per due time. Snoozing or a new trigger time alerts again.
                if (r.LastFiredUtc.HasValue && r.LastFiredUtc.Value >= r.TriggerUtc && !r.SnoozedUntilUtc.HasValue)
                    continue;

                r.LastFiredUtc = now;
                r.SnoozedUntilUtc = null;
                newlyDue.Add(r);
                dirty = true;
            }
            if (dirty) SaveInternalLocked();
        }

        foreach (var item in newlyDue)
            ReminderDue?.Invoke(this, item);

        return newlyDue;
    }

    public bool SnoozeReminder(string reminderId, TimeSpan duration)
    {
        bool changed = false;
        var now = _clock();
        lock (_sync)
        {
            var r = _store.Reminders.FirstOrDefault(x => x.ReminderId == reminderId);
            if (r is not null)
            {
                r.SnoozedUntilUtc = now + duration;
                r.IsDismissed = false;
                SaveInternalLocked();
                changed = true;
            }
        }
        if (changed) DataChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public bool CompleteOrDismissReminder(string reminderId, bool complete = true)
    {
        bool changed = false;
        var now = _clock();
        lock (_sync)
        {
            var r = _store.Reminders.FirstOrDefault(x => x.ReminderId == reminderId);
            if (r is not null)
            {
                if (r.Recurrence != CompanionRecurrence.None && !r.IsCompleted)
                {
                    var nextDate = AdvanceDate(DateOnly.FromDateTime(r.TriggerUtc.LocalDateTime), r.Recurrence);
                    var nextLocal = nextDate.ToDateTime(TimeOnly.FromDateTime(r.TriggerUtc.LocalDateTime));
                    r.TriggerUtc = new DateTimeOffset(nextLocal, TimeZoneInfo.Local.GetUtcOffset(nextLocal)).ToUniversalTime();
                    r.SnoozedUntilUtc = null;
                    r.LastFiredUtc = null;
                }
                else
                {
                    r.IsCompleted = complete;
                    r.IsDismissed = !complete;
                }
                SaveInternalLocked();
                changed = true;
            }
        }
        if (changed) DataChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public void ClearAllCompanionHistory()
    {
        lock (_sync)
        {
            _store.Tasks.RemoveAll(t => t.IsCompleted);
            _store.Reminders.RemoveAll(r => r.IsCompleted || r.IsDismissed);
            SaveInternalLocked();
        }
        DataChanged?.Invoke(this, EventArgs.Empty);
    }

    // ─── DAILY BRIEFING & WORLD CLOCKS ──────────────────────────────────────────────────────

    public DailyBriefingSummary BuildDailyBriefing(
        AppSettings settings,
        WeatherSnapshot? weather,
        IReadOnlyList<CalendarEventItem> todayEvents,
        LiveActivitySnapshot focusSnapshot,
        DateTimeOffset? nowUtc = null)
    {
        var now = (nowUtc ?? _clock()).LocalDateTime;
        var today = DateOnly.FromDateTime(now);
        string greeting = now.Hour switch
        {
            < 12 => "Good morning",
            < 18 => "Good afternoon",
            _ => "Good evening"
        };

        bool dismissedToday;
        lock (_sync) dismissedToday = _store.DismissedBriefingDate == today;

        var tasks = settings.BriefingShowTasks
            ? QueryTasks(includeCompleted: false, todayOnly: true).Take(4).ToList()
            : new List<CompanionTaskItem>();
        var reminders = settings.BriefingShowReminders
            ? GetReminders(includeCompleted: false).Take(4).ToList()
            : new List<CompanionReminderItem>();
        var events = settings.BriefingShowCalendar
            ? todayEvents.OrderBy(e => e.StartTime).Take(4).ToList()
            : new List<CalendarEventItem>();

        return new DailyBriefingSummary(
            Greeting: greeting,
            FormattedDate: now.ToString("dddd, MMMM d"),
            Weather: settings.BriefingShowWeather ? weather : null,
            TodayEvents: events,
            TodayTasks: tasks,
            UpcomingReminders: reminders,
            FocusSnapshot: focusSnapshot,
            IsDismissedToday: dismissedToday);
    }

    public void DismissBriefingForToday()
    {
        var today = DateOnly.FromDateTime(_clock().LocalDateTime);
        lock (_sync)
        {
            _store.DismissedBriefingDate = today;
            SaveInternalLocked();
        }
        DataChanged?.Invoke(this, EventArgs.Empty);
    }

    public static IReadOnlyList<WorldClockEntry> ResolveWorldClocks(IEnumerable<string> timeZoneIds, DateTimeOffset? nowUtc = null)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var list = new List<WorldClockEntry>();
        foreach (var rawId in timeZoneIds)
        {
            if (string.IsNullOrWhiteSpace(rawId)) continue;
            try
            {
                var tz = TimeZoneInfo.FindSystemTimeZoneById(rawId.Trim());
                var converted = TimeZoneInfo.ConvertTime(now, tz);
                string label = rawId.Contains('/') ? rawId.Split('/')[^1].Replace('_', ' ') : tz.StandardName;
                int offsetHours = (int)Math.Round(tz.GetUtcOffset(now).TotalHours);
                string sign = offsetHours >= 0 ? "+" : "";
                list.Add(new WorldClockEntry(tz.Id, label, converted, $"UTC{sign}{offsetHours}"));
            }
            catch
            {
            }
        }
        return list;
    }

    private static DateOnly AdvanceDate(DateOnly date, CompanionRecurrence rec) => rec switch
    {
        CompanionRecurrence.Daily => date.AddDays(1),
        CompanionRecurrence.Weekdays => date.DayOfWeek switch
        {
            DayOfWeek.Friday => date.AddDays(3),
            DayOfWeek.Saturday => date.AddDays(2),
            _ => date.AddDays(1)
        },
        CompanionRecurrence.Weekly => date.AddDays(7),
        CompanionRecurrence.Monthly => date.AddMonths(1),
        _ => date
    };

    private static string DeriveNoteTitle(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "Quick Note";
        var line = body.Trim().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Quick Note";
        return line.Length <= 42 ? line : line[..39] + "…";
    }

    private void LoadInternal()
    {
        try
        {
            if (File.Exists(_storePath))
            {
                var loaded = JsonSerializer.Deserialize<CompanionStore>(File.ReadAllText(_storePath), JsonOptions);
                if (loaded is not null)
                    _store = loaded;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to load companion store cleanly: {ex.Message}");
            Island.Core.Utilities.DamagedFile.Preserve(_storePath);
        }
    }

    private void SaveInternalLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_storePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = _storePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_store, JsonOptions));
            File.Move(tmp, _storePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to save companion store: {ex.Message}");
        }
    }
}
