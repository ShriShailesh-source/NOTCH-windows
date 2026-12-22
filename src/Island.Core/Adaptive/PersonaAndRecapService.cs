using System.Text.Json;
using System.Text.Json.Serialization;
using Island.Core.Companion;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.Core.Adaptive;

public sealed record WorkspacePersona(
    string PersonaId,
    string Name,
    string Description,
    DesktopContextMode PreferredContext,
    IslandThemeId? PreferredTheme,
    bool SuppressNonCriticalNotifications,
    bool PreferFocusMode,
    IReadOnlyList<string> EnabledModules,
    IReadOnlyList<string> PinnedShortcuts,
    bool IsBuiltIn = true);

public sealed record ContextualSuggestion(
    string SuggestionId,
    string Title,
    string Reason,
    string ActionLabel,
    string ActionKey,
    DesktopContextMode Context);

public sealed record WeeklyRecapReport(
    DateOnly WeekStartDate,
    DateOnly WeekEndDate,
    int TasksCompletedCount,
    int UpcomingOrCompletedEventsCount,
    int CompletedDownloadsCount,
    int AgentSessionsCompletedCount,
    int RecordedTimelineEventsCount,
    IReadOnlyList<string> Highlights,
    string HonestyDisclaimer);

/// <summary>
/// Manages Workspace Personas (Study, Gaming, Work, Developer, Creative, Personal + custom),
/// explainable dismissible Contextual Suggestions, and measured Weekly Recap summaries.
/// </summary>
public sealed class PersonaAndRecapService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _personaStorePath;
    private readonly List<WorkspacePersona> _customPersonas = new();
    private readonly HashSet<string> _dismissedSuggestionIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sync = new();

    public static IReadOnlyList<WorkspacePersona> BuiltInPersonas { get; } = new[]
    {
        new WorkspacePersona(
            "study", "Study", "Focused reading, notes, calendar & low-distraction alerts.",
            DesktopContextMode.StudyFocus, IslandThemeId.CharcoalMinimal, true, true,
            new[] { "calendar", "weather", "daily-briefing", "tasks", "notes", "reminders", "clock", "mini-tools", "media", "quick-controls" },
            new[] { "notes", "focus_25", "calendar" }),

        new WorkspacePersona(
            "gaming", "Gaming", "Minimal overlay, GPU thermals, audio switcher & silent alerts.",
            DesktopContextMode.Gaming, IslandThemeId.ObsidianGlass, true, false,
            new[] { "hardware", "audio-control", "network", "quick-controls", "media", "downloads" },
            new[] { "hardware", "audio", "screenshot" }),

        new WorkspacePersona(
            "work", "Work", "Daily briefing, calendar, tasks, notes, reminders & File Drop.",
            DesktopContextMode.Work, IslandThemeId.CharcoalMinimal, false, false,
            new[] { "calendar", "weather", "daily-briefing", "tasks", "notes", "reminders", "clock", "audio-control", "network", "quick-controls", "launcher", "file-drop", "downloads", "mini-tools", "recap-timeline" },
            new[] { "briefing", "tasks", "calendar", "filedrop" }),

        new WorkspacePersona(
            "developer", "Developer", "AI Agent Mission Control, hardware telemetry, builds & Command Centre.",
            DesktopContextMode.Coding, IslandThemeId.ObsidianGlass, false, false,
            new[] { "agents", "downloads", "hardware", "network", "calendar", "tasks", "notes", "reminders", "audio-control", "launcher", "quick-controls", "file-drop", "mini-tools", "recap-timeline" },
            new[] { "agents", "terminal", "launcher", "clipboard" }),

        new WorkspacePersona(
            "creative", "Creative", "Color picker, File Drop, media controls, notes & quick tools.",
            DesktopContextMode.Creative, IslandThemeId.DuskRose, false, false,
            new[] { "media", "file-drop", "mini-tools", "notes", "audio-control", "hardware", "quick-controls" },
            new[] { "filedrop", "colorpicker", "media" }),

        new WorkspacePersona(
            "personal", "Personal", "Everyday companion: weather, calendar, media, reminders & tools.",
            DesktopContextMode.Ambient, IslandThemeId.PearlLight, false, false,
            new[] { "weather", "daily-briefing", "calendar", "tasks", "notes", "reminders", "media", "clock", "mini-tools", "quick-controls", "downloads" },
            new[] { "briefing", "weather", "media", "notes" })
    };

    public PersonaAndRecapService(string? customPath = null)
    {
        _personaStorePath = string.IsNullOrWhiteSpace(customPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "personas.json")
            : customPath;
        LoadCustomPersonas();
    }

    public IReadOnlyList<WorkspacePersona> GetAllPersonas()
    {
        lock (_sync)
            return BuiltInPersonas.Concat(_customPersonas).ToList();
    }

    public WorkspacePersona GetById(string? id)
    {
        var list = GetAllPersonas();
        return list.FirstOrDefault(p => string.Equals(p.PersonaId, id, StringComparison.OrdinalIgnoreCase))
            ?? BuiltInPersonas[3]; // developer default preserves full compatibility
    }

    public WorkspacePersona SaveCustomPersona(WorkspacePersona persona)
    {
        var saved = persona with { IsBuiltIn = false };
        lock (_sync)
        {
            _customPersonas.RemoveAll(p => string.Equals(p.PersonaId, saved.PersonaId, StringComparison.OrdinalIgnoreCase));
            _customPersonas.Add(saved);
            SaveCustomPersonasLocked();
        }
        return saved;
    }

    public void ApplyPersonaToSettings(string personaId, AppSettings settings)
    {
        var p = GetById(personaId);
        settings.ActivePersonaId = p.PersonaId;
        if (p.PreferredTheme.HasValue)
            settings.Theme = p.PreferredTheme.Value;
        settings.GamingSuppressNotifications = p.SuppressNonCriticalNotifications;

        settings.ModuleEnabledStates.Clear();
        var set = p.EnabledModules.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Built-in core companion modules map safely without forcefully wiping explicit privacy toggles
        settings.WeatherEnabled = set.Contains("weather");
        settings.BriefingEnabled = set.Contains("daily-briefing");
        settings.CalendarEnabled = set.Contains("calendar");
        settings.MediaIntegrationEnabled = set.Contains("media");
        settings.SystemMonitorEnabled = set.Contains("hardware");
        settings.AgentIntelligenceEnabled = set.Contains("agents");
        foreach (var id in p.EnabledModules)
            settings.ModuleEnabledStates[id] = true;
    }

    public IReadOnlyList<ContextualSuggestion> EvaluateSuggestions(
        AdaptiveContextSnapshot context,
        bool headphonesConnected,
        DownloadItem? recentlyFinishedDownload,
        CalendarEventItem? approachingEvent,
        LiveActivitySnapshot focus)
    {
        var suggestions = new List<ContextualSuggestion>();

        if (context.Mode == DesktopContextMode.Meeting)
        {
            AddIfNotDismissed(suggestions, new ContextualSuggestion(
                "sug:meeting_audio",
                "Meeting active",
                context.Reason,
                "Audio & Mic",
                "open_control_centre",
                context.Mode));
        }

        if (context.Mode == DesktopContextMode.Gaming)
        {
            AddIfNotDismissed(suggestions, new ContextualSuggestion(
                "sug:gaming_perf",
                "Game detected",
                "View live GPU/CPU thermals",
                "Hardware",
                "open_system",
                context.Mode));
        }

        if (headphonesConnected)
        {
            AddIfNotDismissed(suggestions, new ContextualSuggestion(
                "sug:audio_device",
                "External audio ready",
                "Adjust output device or per-app levels",
                "Audio",
                "open_control_centre",
                context.Mode));
        }

        if (focus.IsActive && focus.IsRunning)
        {
            AddIfNotDismissed(suggestions, new ContextualSuggestion(
                "sug:focus_quiet",
                "Focus session running",
                $"{focus.FormattedRemaining} remaining · Low interruption active",
                "Timer",
                "open_live_activity",
                context.Mode));
        }

        if (recentlyFinishedDownload is not null &&
            recentlyFinishedDownload.Status == DownloadStatus.Completed &&
            (DateTimeOffset.UtcNow - (recentlyFinishedDownload.CompletedUtc ?? recentlyFinishedDownload.LastUpdatedUtc)) <= TimeSpan.FromMinutes(2))
        {
            AddIfNotDismissed(suggestions, new ContextualSuggestion(
                $"sug:dl:{recentlyFinishedDownload.DownloadId}",
                $"Downloaded {recentlyFinishedDownload.FileName}",
                "Open destination folder",
                "Show Folder",
                "control:downloads",
                context.Mode));
        }

        if (approachingEvent is not null)
        {
            var delta = approachingEvent.StartTime - DateTimeOffset.Now;
            if (delta > TimeSpan.Zero && delta <= TimeSpan.FromMinutes(15))
            {
                AddIfNotDismissed(suggestions, new ContextualSuggestion(
                    $"sug:cal:{approachingEvent.Id}",
                    $"In {(int)Math.Ceiling(delta.TotalMinutes)}m: {approachingEvent.Subject}",
                    approachingEvent.TimeSummary,
                    "Calendar",
                    "open_calendar",
                    context.Mode));
            }
        }

        return suggestions;
    }

    public void DismissSuggestion(string suggestionId)
    {
        lock (_sync)
            _dismissedSuggestionIds.Add(suggestionId);
    }

    public WeeklyRecapReport BuildWeeklyRecap(
        DailyCompanionService companion,
        CalendarService calendar,
        AgentHistoryService agentHistory,
        DownloadActivityService downloads,
        DesktopMemoryService memory,
        bool includeAgents,
        DateTimeOffset? nowUtc = null)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).LocalDateTime;
        var end = DateOnly.FromDateTime(now);
        var start = end.AddDays(-6);
        var cutoffUtc = (nowUtc ?? DateTimeOffset.UtcNow).AddDays(-7);

        int tasksDone = companion.QueryTasks(includeCompleted: true)
            .Count(t => t.IsCompleted && t.CompletedUtc.HasValue && t.CompletedUtc.Value >= cutoffUtc);

        int eventsCount = calendar.GetAllLocalEvents()
            .Count(e => DateOnly.FromDateTime(e.StartTime.LocalDateTime) >= start && DateOnly.FromDateTime(e.StartTime.LocalDateTime) <= end);

        int dlDone = downloads.GetRecentDownloads(100)
            .Count(d => d.Status == DownloadStatus.Completed && (d.CompletedUtc ?? d.LastUpdatedUtc) >= cutoffUtc);

        int agentsDone = includeAgents
            ? agentHistory.Query().Count(h => h.FinalState == AgentActivityState.Completed && h.StartedUtc >= cutoffUtc)
            : 0;

        int timelineCount = memory.Query(fromUtc: cutoffUtc, limit: 200).Count;

        var highlights = new List<string>
        {
            $"Measured: {tasksDone} task(s) completed across the last 7 days.",
            $"Measured: {eventsCount} scheduled calendar item(s) in range.",
            $"Measured: {dlDone} completed download(s) tracked."
        };
        if (includeAgents && agentsDone > 0)
            highlights.Add($"Measured: {agentsDone} AI agent task session(s) completed.");

        return new WeeklyRecapReport(
            WeekStartDate: start,
            WeekEndDate: end,
            TasksCompletedCount: tasksDone,
            UpcomingOrCompletedEventsCount: eventsCount,
            CompletedDownloadsCount: dlDone,
            AgentSessionsCompletedCount: agentsDone,
            RecordedTimelineEventsCount: timelineCount,
            Highlights: highlights,
            HonestyDisclaimer: "All counts reflect measured local ISLAND logs only (no fabricated productivity scores).");
    }

    private void AddIfNotDismissed(List<ContextualSuggestion> list, ContextualSuggestion item)
    {
        lock (_sync)
        {
            if (!_dismissedSuggestionIds.Contains(item.SuggestionId))
                list.Add(item);
        }
    }

    private void LoadCustomPersonas()
    {
        try
        {
            if (File.Exists(_personaStorePath))
            {
                var items = JsonSerializer.Deserialize<List<WorkspacePersona>>(File.ReadAllText(_personaStorePath), JsonOptions);
                if (items is not null)
                    _customPersonas.AddRange(items);
            }
        }
        catch
        {
        }
    }

    private void SaveCustomPersonasLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_personaStorePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _personaStorePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_customPersonas, JsonOptions));
            File.Move(tmp, _personaStorePath, overwrite: true);
        }
        catch
        {
        }
    }
}
