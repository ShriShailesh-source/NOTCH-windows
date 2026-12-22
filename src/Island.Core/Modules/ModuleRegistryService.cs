using Island.Core.Intelligence;
using Island.Core.Models;

namespace Island.Core.Modules;

public enum ModuleCategory
{
    Companion = 0,
    Productivity = 1,
    Media = 2,
    System = 3,
    Intelligence = 4,
    Utilities = 5
}

public sealed class ModuleDescriptor
{
    public string ModuleId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public ModuleCategory Category { get; init; }
    public string IconKey { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public bool IsAvailable { get; set; } = true;
    public string AvailabilityNote { get; set; } = "Ready";
    public bool IsEnabled { get; set; } = true;
    public string RequiredPermissions { get; init; } = "Local only";
    public IReadOnlyList<string> ConfigKeys { get; init; } = Array.Empty<string>();
    public IReadOnlyList<DesktopContextMode> SupportedContexts { get; init; } = Array.Empty<DesktopContextMode>();
    public IslandState? PrimaryState { get; init; }
    public string ResourceRequirement { get; init; } = "Lightweight";
    public bool DefaultVisible { get; init; } = true;
    public IReadOnlyList<string> Dependencies { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Central registry for all ISLAND desktop companion modules so features can be independently
/// enabled, disabled, checked for availability/dependencies, and surfaced per workspace persona.
/// </summary>
public sealed class ModuleRegistryService
{
    private readonly object _sync = new();
    private readonly Dictionary<string, ModuleDescriptor> _modules = new(StringComparer.OrdinalIgnoreCase);

    public event EventHandler? RegistryChanged;

    public ModuleRegistryService(AppSettings? settings = null)
    {
        RegisterBuiltInModules();
        if (settings is not null)
            ApplySettings(settings);
    }

    private void RegisterBuiltInModules()
    {
        var all = new[]
        {
            new ModuleDescriptor
            {
                ModuleId = "media",
                DisplayName = "Media & Audio",
                Category = ModuleCategory.Media,
                IconKey = "MusicNote",
                Description = "Windows SMTC playback controls, progress, album art, and subtle equalizer.",
                RequiredPermissions = "Windows Media Transport session access",
                ConfigKeys = new[] { nameof(AppSettings.MediaIntegrationEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Media, DesktopContextMode.Ambient, DesktopContextMode.Work, DesktopContextMode.StudyFocus },
                PrimaryState = IslandState.Media,
                ResourceRequirement = "Event-driven SMTC",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "calendar",
                DisplayName = "Calendar",
                Category = ModuleCategory.Companion,
                IconKey = "Calendar",
                Description = "Monthly calendar with local events and read-only Windows Calendar sync.",
                RequiredPermissions = "Optional Windows AppointmentStore permission",
                ConfigKeys = new[] { nameof(AppSettings.CalendarEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Work, DesktopContextMode.StudyFocus, DesktopContextMode.Meeting, DesktopContextMode.Ambient },
                PrimaryState = IslandState.Calendar,
                ResourceRequirement = "On-demand + local JSON",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "weather",
                DisplayName = "Weather",
                Category = ModuleCategory.Companion,
                IconKey = "Weather",
                Description = "Forecasts, hourly/daily outlooks, feels-like, wind, and sunrise/sunset via Open-Meteo.",
                RequiredPermissions = "Manual city configuration + HTTPS Open-Meteo query",
                ConfigKeys = new[] { nameof(AppSettings.WeatherEnabled), nameof(AppSettings.WeatherLocationQuery), nameof(AppSettings.WeatherTemperatureUnit) },
                SupportedContexts = new[] { DesktopContextMode.Ambient, DesktopContextMode.Work, DesktopContextMode.StudyFocus },
                PrimaryState = IslandState.DailyCompanion,
                ResourceRequirement = "Cached every 30 min",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "daily-briefing",
                DisplayName = "Daily Briefing",
                Category = ModuleCategory.Companion,
                IconKey = "Sun",
                Description = "Morning, afternoon, and evening summary of calendar, tasks, weather, and reminders.",
                RequiredPermissions = "Local state aggregation",
                ConfigKeys = new[] { nameof(AppSettings.BriefingEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Work, DesktopContextMode.StudyFocus, DesktopContextMode.Ambient },
                PrimaryState = IslandState.DailyCompanion,
                ResourceRequirement = "On-demand",
                DefaultVisible = true,
                Dependencies = new[] { "calendar", "tasks", "reminders" }
            },
            new ModuleDescriptor
            {
                ModuleId = "tasks",
                DisplayName = "Tasks & Checklists",
                Category = ModuleCategory.Productivity,
                IconKey = "CheckSquare",
                Description = "Persistent local tasks with priorities, due dates, categories, and recurrence.",
                RequiredPermissions = "Local storage",
                SupportedContexts = new[] { DesktopContextMode.Work, DesktopContextMode.StudyFocus, DesktopContextMode.Coding },
                PrimaryState = IslandState.DailyCompanion,
                ResourceRequirement = "On-demand + local JSON",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "notes",
                DisplayName = "Quick Notes",
                Category = ModuleCategory.Productivity,
                IconKey = "Note",
                Description = "Fast capture notes, pinned checklists, tags, search, and automatic local save.",
                RequiredPermissions = "Local storage",
                SupportedContexts = new[] { DesktopContextMode.StudyFocus, DesktopContextMode.Work, DesktopContextMode.Creative },
                PrimaryState = IslandState.DailyCompanion,
                ResourceRequirement = "On-demand + local JSON",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "reminders",
                DisplayName = "Reminders",
                Category = ModuleCategory.Productivity,
                IconKey = "Bell",
                Description = "One-time and recurring reminders with snooze and sleep/resume catch-up.",
                RequiredPermissions = "Local scheduler + ISLAND notifications",
                ConfigKeys = new[] { nameof(AppSettings.NotificationsEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Work, DesktopContextMode.StudyFocus, DesktopContextMode.Ambient },
                PrimaryState = IslandState.DailyCompanion,
                ResourceRequirement = "Coarse scheduler tick",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "clock",
                DisplayName = "Clocks & Timers",
                Category = ModuleCategory.Companion,
                IconKey = "Clock",
                Description = "World time zones, stopwatch, countdown timers, and Focus live activities.",
                RequiredPermissions = "Local system clock",
                SupportedContexts = new[] { DesktopContextMode.StudyFocus, DesktopContextMode.Work, DesktopContextMode.Ambient },
                PrimaryState = IslandState.LiveActivity,
                ResourceRequirement = "Zero overhead when idle",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "audio-control",
                DisplayName = "Audio Intelligence",
                Category = ModuleCategory.System,
                IconKey = "Speaker",
                Description = "Master/per-app volume, mic mute, input/output selection via Windows Core Audio.",
                RequiredPermissions = "Windows Core Audio COM endpoints",
                SupportedContexts = new[] { DesktopContextMode.Meeting, DesktopContextMode.Media, DesktopContextMode.Gaming, DesktopContextMode.Ambient },
                PrimaryState = IslandState.ControlCentre,
                ResourceRequirement = "On-demand endpoint query",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "hardware",
                DisplayName = "Hardware Monitor",
                Category = ModuleCategory.System,
                IconKey = "Cpu",
                Description = "CPU, RAM, GPU, VRAM, disk space, battery, and Windows power mode metrics.",
                RequiredPermissions = "PDH counters & non-elevated nvidia-smi",
                ConfigKeys = new[] { nameof(AppSettings.SystemMonitorEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Gaming, DesktopContextMode.Coding, DesktopContextMode.Creative },
                PrimaryState = IslandState.SystemStatus,
                ResourceRequirement = "Cached >= 3.5s while open",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "network",
                DisplayName = "Network Monitor",
                Category = ModuleCategory.System,
                IconKey = "Wifi",
                Description = "Download/upload speeds, active adapter details, Wi-Fi signal, and manual latency test.",
                RequiredPermissions = "NetworkInterface + user-triggered ICMP",
                SupportedContexts = new[] { DesktopContextMode.Downloading, DesktopContextMode.Gaming, DesktopContextMode.Work },
                PrimaryState = IslandState.ControlCentre,
                ResourceRequirement = "Event/delta while visible",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "quick-controls",
                DisplayName = "Quick Controls",
                Category = ModuleCategory.System,
                IconKey = "Sliders",
                Description = "Brightness, power/display/Bluetooth/Wi-Fi shortcuts, Night Light, Screenshot & Explorer.",
                RequiredPermissions = "Windows monitor DDC/WMI & ms-settings URIs",
                SupportedContexts = new[] { DesktopContextMode.Ambient, DesktopContextMode.Meeting, DesktopContextMode.Work },
                PrimaryState = IslandState.ControlCentre,
                ResourceRequirement = "On-demand",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "launcher",
                DisplayName = "Universal Launcher",
                Category = ModuleCategory.Utilities,
                IconKey = "Search",
                Description = "Spotlight-style launcher (Ctrl+Alt+Space) for apps, files, modules, and commands.",
                RequiredPermissions = "Global hotkey + configured local folder index",
                ConfigKeys = new[] { nameof(AppSettings.CommandCentreHotkey), nameof(AppSettings.LauncherExcludedFolders) },
                SupportedContexts = new[] { DesktopContextMode.Ambient, DesktopContextMode.Work, DesktopContextMode.Coding, DesktopContextMode.StudyFocus },
                ResourceRequirement = "Background incremental index",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "clipboard-studio",
                DisplayName = "Clipboard Studio",
                Category = ModuleCategory.Intelligence,
                IconKey = "Clipboard",
                Description = "Opt-in local clipboard history with secret redaction and Code/JSON/URL/Table preview.",
                RequiredPermissions = "Explicit user opt-in + WM_CLIPBOARDUPDATE",
                ConfigKeys = new[] { nameof(AppSettings.ClipboardMonitoringEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Coding, DesktopContextMode.Work, DesktopContextMode.Creative },
                PrimaryState = IslandState.Intelligence,
                ResourceRequirement = "Disabled until opted in",
                DefaultVisible = false
            },
            new ModuleDescriptor
            {
                ModuleId = "file-drop",
                DisplayName = "File Drop Zone",
                Category = ModuleCategory.Utilities,
                IconKey = "FolderDrop",
                Description = "Drag-and-drop shelf for quick Open With, Move, Copy, ZIP archive, and Explorer actions.",
                RequiredPermissions = "User drag-and-drop + confirmation for destructive ops",
                SupportedContexts = new[] { DesktopContextMode.Work, DesktopContextMode.Creative, DesktopContextMode.Coding },
                PrimaryState = IslandState.FileDrop,
                ResourceRequirement = "On-demand",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "downloads",
                DisplayName = "Download Intelligence",
                Category = ModuleCategory.Intelligence,
                IconKey = "Download",
                Description = "Real-time download progress, transfer rate, ETA, and Zone.Identifier domain tracking.",
                RequiredPermissions = "Downloads FileSystemWatcher",
                ConfigKeys = new[] { nameof(AppSettings.ActivityRadarEnabled), nameof(AppSettings.RadarMonitorDownloads) },
                SupportedContexts = new[] { DesktopContextMode.Downloading, DesktopContextMode.Ambient, DesktopContextMode.Work },
                PrimaryState = IslandState.AgentActivity,
                ResourceRequirement = "Event-driven FileSystemWatcher",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "agents",
                DisplayName = "AI Agent Mission Control",
                Category = ModuleCategory.Intelligence,
                IconKey = "Spark",
                Description = "Live activity monitoring for Codex, Claude Code, Google Antigravity, and ChatGPT.",
                RequiredPermissions = "Named Pipe hooks + process presence + optional ChatGPT browser bridge",
                ConfigKeys = new[] { nameof(AppSettings.AgentIntelligenceEnabled), nameof(AppSettings.ChatGptBrowserBridgeEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Coding, DesktopContextMode.Work },
                PrimaryState = IslandState.AgentActivity,
                ResourceRequirement = "Event-driven pipe + coarse process check",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "mini-tools",
                DisplayName = "Mini Tools",
                Category = ModuleCategory.Utilities,
                IconKey = "Tools",
                Description = "Calculator, unit converter, offline QR code generator, color picker, timezone & screenshot.",
                RequiredPermissions = "Local computation + on-demand screen pixel read",
                SupportedContexts = new[] { DesktopContextMode.StudyFocus, DesktopContextMode.Creative, DesktopContextMode.Work, DesktopContextMode.Coding },
                PrimaryState = IslandState.MiniTools,
                ResourceRequirement = "On-demand",
                DefaultVisible = true
            },
            new ModuleDescriptor
            {
                ModuleId = "recap-timeline",
                DisplayName = "Desktop Timeline & Recap",
                Category = ModuleCategory.Intelligence,
                IconKey = "History",
                Description = "Opt-in local activity timeline and honest weekly recap of measured achievements.",
                RequiredPermissions = "Local JSON storage + privacy exclusions",
                ConfigKeys = new[] { nameof(AppSettings.DesktopMemoryEnabled), nameof(AppSettings.WeeklyRecapEnabled) },
                SupportedContexts = new[] { DesktopContextMode.Work, DesktopContextMode.StudyFocus, DesktopContextMode.Ambient },
                PrimaryState = IslandState.Intelligence,
                ResourceRequirement = "Low-frequency local log",
                DefaultVisible = true
            }
        };

        foreach (var m in all)
            _modules[m.ModuleId] = m;
    }

    public IReadOnlyList<ModuleDescriptor> GetAll()
    {
        lock (_sync)
            return _modules.Values.ToList();
    }

    public ModuleDescriptor? Get(string moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId)) return null;
        lock (_sync)
            return _modules.TryGetValue(moduleId, out var d) ? d : null;
    }

    public bool IsEnabled(string moduleId)
    {
        lock (_sync)
        {
            if (!_modules.TryGetValue(moduleId, out var d) || !d.IsEnabled)
                return false;
            foreach (var dep in d.Dependencies)
            {
                if (_modules.TryGetValue(dep, out var depMod) && !depMod.IsEnabled)
                    return false;
            }
            return true;
        }
    }

    public bool SetEnabled(string moduleId, bool enabled)
    {
        bool changed = false;
        lock (_sync)
        {
            if (_modules.TryGetValue(moduleId, out var d) && d.IsEnabled != enabled)
            {
                d.IsEnabled = enabled;
                changed = true;
            }
        }
        if (changed)
            RegistryChanged?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public void SetAvailability(string moduleId, bool available, string note)
    {
        bool changed = false;
        lock (_sync)
        {
            if (_modules.TryGetValue(moduleId, out var d) &&
                (d.IsAvailable != available || !string.Equals(d.AvailabilityNote, note, StringComparison.Ordinal)))
            {
                d.IsAvailable = available;
                d.AvailabilityNote = note;
                changed = true;
            }
        }
        if (changed)
            RegistryChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<ModuleDescriptor> GetEnabledForContext(DesktopContextMode context)
    {
        lock (_sync)
        {
            return _modules.Values
                .Where(m => m.IsEnabled && (m.SupportedContexts.Count == 0 || m.SupportedContexts.Contains(context)))
                .ToList();
        }
    }

    public void ApplySettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_sync)
        {
            // Explicit per-module map overrides defaults when populated
            if (settings.ModuleEnabledStates.Count > 0)
            {
                foreach (var (id, enabled) in settings.ModuleEnabledStates)
                {
                    if (_modules.TryGetValue(id, out var d))
                        d.IsEnabled = enabled;
                }
            }

            // Legacy feature flags stay authoritative for backward compatibility
            if (_modules.TryGetValue("media", out var media)) media.IsEnabled = settings.MediaIntegrationEnabled;
            if (_modules.TryGetValue("calendar", out var cal)) cal.IsEnabled = settings.CalendarEnabled;
            if (_modules.TryGetValue("hardware", out var hw)) hw.IsEnabled = settings.SystemMonitorEnabled;
            if (_modules.TryGetValue("weather", out var wx)) wx.IsEnabled = settings.WeatherEnabled;
            if (_modules.TryGetValue("daily-briefing", out var br)) br.IsEnabled = settings.BriefingEnabled;
            if (_modules.TryGetValue("clipboard-studio", out var cb)) cb.IsEnabled = settings.ClipboardMonitoringEnabled;
            if (_modules.TryGetValue("agents", out var ag)) ag.IsEnabled = settings.AgentIntelligenceEnabled;
            if (_modules.TryGetValue("downloads", out var dl)) dl.IsEnabled = settings.ActivityRadarEnabled && settings.RadarMonitorDownloads;
            if (_modules.TryGetValue("recap-timeline", out var mem)) mem.IsEnabled = settings.DesktopMemoryEnabled;
        }
        RegistryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SyncToSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_sync)
        {
            settings.ModuleEnabledStates.Clear();
            foreach (var m in _modules.Values)
                settings.ModuleEnabledStates[m.ModuleId] = m.IsEnabled;

            if (_modules.TryGetValue("media", out var media)) settings.MediaIntegrationEnabled = media.IsEnabled;
            if (_modules.TryGetValue("calendar", out var cal)) settings.CalendarEnabled = cal.IsEnabled;
            if (_modules.TryGetValue("hardware", out var hw)) settings.SystemMonitorEnabled = hw.IsEnabled;
            if (_modules.TryGetValue("weather", out var wx)) settings.WeatherEnabled = wx.IsEnabled;
            if (_modules.TryGetValue("daily-briefing", out var br)) settings.BriefingEnabled = br.IsEnabled;
            if (_modules.TryGetValue("clipboard-studio", out var cb)) settings.ClipboardMonitoringEnabled = cb.IsEnabled;
            if (_modules.TryGetValue("agents", out var ag)) settings.AgentIntelligenceEnabled = ag.IsEnabled;
            if (_modules.TryGetValue("recap-timeline", out var mem)) settings.DesktopMemoryEnabled = mem.IsEnabled;
        }
    }
}
