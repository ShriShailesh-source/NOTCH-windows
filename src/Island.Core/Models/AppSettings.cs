using System.Text.Json.Serialization;

namespace Island.Core.Models;

public sealed class AppSettings
{
    public bool StartWithWindows { get; set; } = false;

    // Intelligent Visibility & Non-Interference defaults
    public IslandVisibilityMode VisibilityMode { get; set; } = IslandVisibilityMode.Automatic;
    public bool AlwaysOnTop { get; set; } = false;
    public bool IsPinned { get; set; } = false;
    public bool PersistPinState { get; set; } = true;

    // Hover Activation & Graceful Collapse
    public bool HoverActivationEnabled { get; set; } = true;
    public HoverSensitivity HoverSensitivity { get; set; } = HoverSensitivity.Balanced;
    public int HoverCollapseDelayMs { get; set; } = 250;
    public int HoverZoneWidthPx { get; set; } = 180;
    public int HoverZoneHeightPx { get; set; } = 10;
    public bool HoverHighlightEnabled { get; set; } = true;
    public bool PetEnabled { get; set; } = true;
    public bool KeepAgentPillVisible { get; set; }
    public bool WalkingPetEnabled { get; set; } = true;

    // Updates
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>The last version an alert was shown for, so each is announced once.</summary>
    public string AnnouncedVersion { get; set; } = string.Empty;

    // Fullscreen, Gaming & Interaction
    public bool HideInFullscreen { get; set; } = true;
    public bool HideInGames { get; set; } = true;
    public bool RestoreAfterFullscreen { get; set; } = true;
    public bool GamingModeEnabled { get; set; } = true;
    public bool ClickToExpandEnabled { get; set; } = true;
    public bool AutoCollapseOnOutsideClick { get; set; } = true;

    // Positioning
    public IslandPositionAnchor PositionAnchor { get; set; } = IslandPositionAnchor.TopCenter;
    public IslandPositionPreset PositionPreset { get; set; } = IslandPositionPreset.Standard;
    public int TopMarginPx { get; set; } = 10;
    public int HorizontalOffsetPx { get; set; } = 0;

    public double CompactWidth { get; set; } = 184;
    public double CompactHeight { get; set; } = 32;

    public bool Use24HourClock { get; set; } = true;
    public bool ShowDateInCompact { get; set; } = true;

    public bool AnimationsEnabled { get; set; } = true;
    public bool ReducedMotion { get; set; } = false;
    public AnimationIntensity AnimationIntensity { get; set; } = AnimationIntensity.Balanced;
    public double AnimationSpeed { get; set; } = 1.0; // 0.5x .. 2.0x
    public double Opacity { get; set; } = 0.96;       // 0.72 .. 1.0
    public CompactAppearanceStyle CompactStyle { get; set; } = CompactAppearanceStyle.Ambient;
    [JsonConverter(typeof(HomeStyleConverter))]
    public HomeScreenStyle HomeStyle { get; set; } = HomeScreenStyle.Classic;

    public IslandThemeId Theme { get; set; } = IslandThemeId.ObsidianGlass;
    public IslandAccentId Accent { get; set; } = IslandAccentId.Silver;

    public bool MediaIntegrationEnabled { get; set; } = true;
    public bool CalendarEnabled { get; set; } = true;
    public bool SystemMonitorEnabled { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;
    public bool WindowsNotificationsBridgeEnabled { get; set; } = false;

    public int NotificationDurationSeconds { get; set; } = 4;
    public string SelectedMonitorDeviceName { get; set; } = string.Empty;

    // ISLAND Intelligence (AI Agent Command Centre)
    public bool AgentIntelligenceEnabled { get; set; } = true;
    public bool AgentEnableClaudeCode { get; set; } = true;
    public bool AgentEnableCodex { get; set; } = true;
    public bool AgentEnableAntigravity { get; set; } = true;
    public bool AgentEnableChatGPT { get; set; } = true;
    public bool AgentNotifyClaudeCode { get; set; } = true;
    public bool AgentNotifyCodex { get; set; } = true;
    public bool AgentNotifyAntigravity { get; set; } = true;
    public bool AgentNotifyChatGPT { get; set; } = true;
    public bool AgentNotifyOnStart { get; set; } = true;
    public bool AgentNotifyOnFileEdit { get; set; } = false;
    public bool AgentNotifyOnTests { get; set; } = true;
    public bool AgentNotifyOnApproval { get; set; } = true;
    /// <summary>Shows Allow and Deny when Claude asks for permission.</summary>
    public bool AnswerAgentsFromIsland { get; set; } = true;
    public bool AgentNotifyOnCompletion { get; set; } = true;
    public int AgentHistoryRetentionDays { get; set; } = 14;

    // Windows Intelligence Layer (Radar, Adaptive Context, ROG Performance, Privacy-First Clipboard & Memory)
    public bool ActivityRadarEnabled { get; set; } = true;
    public bool RadarMonitorBuilds { get; set; } = true;
    public bool RadarMonitorGit { get; set; } = true;
    public bool RadarMonitorDownloads { get; set; } = true;
    public bool RadarMonitorInstallsAndArchives { get; set; } = true;
    public bool RadarMonitorRenders { get; set; } = true;
    public bool AdaptiveContextEnabled { get; set; } = true;
    public bool GamingOverlayStripEnabled { get; set; } = true;
    public bool GamingSuppressNotifications { get; set; } = true;
    public bool ClipboardMonitoringEnabled { get; set; } = false; // Opt-in for privacy
    public bool DesktopMemoryEnabled { get; set; } // Activity history: off until the user turns it on
    public bool MemoryRecordActivities { get; set; } = true;
    public bool MemoryRecordAgents { get; set; } = true;
    public bool MemoryRecordDownloads { get; set; } = true;
    public int DesktopMemoryRetentionDays { get; set; } = 14;
    public string DesktopMemoryExcludedFolders { get; set; } = string.Empty;
    public string DesktopMemoryExcludedApps { get; set; } = string.Empty;
    public string CommandCentreHotkey { get; set; } = "Ctrl+Alt+Space"; // or "Off"
    public string HotkeyWarningShownFor { get; set; } = string.Empty; // the shortcut already reported as taken

    // v9.0 Visual Evolution & Universal Companion Settings
    public int SettingsSchemaVersion { get; set; } = 10;
    public bool OnboardingCompleted { get; set; } = true; // True on upgraded installs; first-run helper sets false on fresh file
    public string ActivePersonaId { get; set; } = "developer";
    public Intelligence.DesktopContextMode? ContextManualOverride { get; set; }
    public Dictionary<string, bool> ModuleEnabledStates { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ModuleOrder { get; set; } = new();
    public string CustomAccentHex { get; set; } = string.Empty;
    public double CornerRadiusScale { get; set; } = 1.0; // 0.8 .. 1.25
    public double FontScale { get; set; } = 1.0;         // 0.9 .. 1.15

    // Weather & Daily Companion
    public bool WeatherEnabled { get; set; } = true;
    public string WeatherLocationQuery { get; set; } = string.Empty;
    public string WeatherTemperatureUnit { get; set; } = "C"; // "C" or "F"
    public bool BriefingEnabled { get; set; } = true;
    public bool BriefingShowWeather { get; set; } = true;
    public bool BriefingShowCalendar { get; set; } = true;
    public bool BriefingShowTasks { get; set; } = true;
    public bool BriefingShowReminders { get; set; } = true;
    public List<string> WorldTimeZones { get; set; } = new() { "UTC", "America/New_York", "Europe/London" };

    // Launcher, ChatGPT Bridge & Privacy Controls
    public string LauncherExcludedFolders { get; set; } = string.Empty;
    public bool ChatGptBrowserBridgeEnabled { get; set; } // Off until the user turns it on
    public int ChatGptBrowserBridgePort { get; set; } = 47629;
    public bool WeeklyRecapEnabled { get; set; } = true;
    public bool AmbientCompactShowNextActivity { get; set; } = true;

    public bool IsProviderEnabled(Intelligence.AgentKind kind) => kind switch
    {
        Intelligence.AgentKind.ClaudeCode => AgentEnableClaudeCode,
        Intelligence.AgentKind.OpenAICodex => AgentEnableCodex,
        Intelligence.AgentKind.Antigravity => AgentEnableAntigravity,
        Intelligence.AgentKind.ChatGPT => AgentEnableChatGPT,
        _ => true
    };

    public bool IsProviderNotificationEnabled(Intelligence.AgentKind kind) => kind switch
    {
        Intelligence.AgentKind.ClaudeCode => AgentNotifyClaudeCode,
        Intelligence.AgentKind.OpenAICodex => AgentNotifyCodex,
        Intelligence.AgentKind.Antigravity => AgentNotifyAntigravity,
        Intelligence.AgentKind.ChatGPT => AgentNotifyChatGPT,
        _ => true
    };

    [JsonIgnore]
    public static AppSettings Default => new();

    public void Normalize()
    {
        TopMarginPx = Math.Clamp(TopMarginPx, 0, 120);
        HorizontalOffsetPx = Math.Clamp(HorizontalOffsetPx, -1200, 1200);
        CompactWidth = Math.Clamp(CompactWidth, 140, 360);
        CompactHeight = Math.Clamp(CompactHeight, 28, 52);
        if (SettingsSchemaVersion < 9 && HoverCollapseDelayMs == 450) HoverCollapseDelayMs = 250; // the old default felt slow to close
        HoverCollapseDelayMs = Math.Clamp(HoverCollapseDelayMs, 200, 1500);
        HoverZoneWidthPx = Math.Clamp(HoverZoneWidthPx, 100, 320);
        HoverZoneHeightPx = Math.Clamp(HoverZoneHeightPx, 4, 24);
        AnimationSpeed = Math.Clamp(AnimationSpeed, 0.5, 2.0);
        Opacity = Math.Clamp(Opacity, 0.72, 1.0);
        NotificationDurationSeconds = Math.Clamp(NotificationDurationSeconds, 2, 12);
        AgentHistoryRetentionDays = Math.Clamp(AgentHistoryRetentionDays, 1, 90);
        DesktopMemoryRetentionDays = Math.Clamp(DesktopMemoryRetentionDays, 1, 90);
        // Once only: move off the brownish champagne accent. It can still be picked again in Settings.
        if (SettingsSchemaVersion < 10 && Accent == IslandAccentId.Champagne) Accent = IslandAccentId.IceBlue;
        // Once only: blue now belongs to the calendar, so the old blue default becomes silver
        if (SettingsSchemaVersion < 11 && Accent == IslandAccentId.IceBlue) Accent = IslandAccentId.Silver;
        SettingsSchemaVersion = Math.Max(11, SettingsSchemaVersion);
        CornerRadiusScale = Math.Clamp(CornerRadiusScale, 0.8, 1.25);
        FontScale = Math.Clamp(FontScale, 0.9, 1.15);
        if (!Enum.IsDefined(AnimationIntensity))
            AnimationIntensity = AnimationIntensity.Balanced;
        if (!Enum.IsDefined(HomeStyle))
            HomeStyle = HomeScreenStyle.Classic;
        if (!Enum.IsDefined(CompactStyle))
            CompactStyle = CompactAppearanceStyle.Ambient;
        ChatGptBrowserBridgePort = Math.Clamp(ChatGptBrowserBridgePort, 1024, 65535);
        if (!string.Equals(WeatherTemperatureUnit, "F", StringComparison.OrdinalIgnoreCase))
            WeatherTemperatureUnit = "C";
        else
            WeatherTemperatureUnit = "F";
        if (string.IsNullOrWhiteSpace(ActivePersonaId))
            ActivePersonaId = "developer";
        ModuleEnabledStates ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        ModuleOrder ??= new List<string>();
        WorldTimeZones ??= new List<string> { "UTC", "America/New_York", "Europe/London" };
        if (string.IsNullOrWhiteSpace(CommandCentreHotkey))
            CommandCentreHotkey = "Ctrl+Alt+Space";

        if (!Enum.IsDefined(VisibilityMode))
            VisibilityMode = IslandVisibilityMode.Automatic;
        if (!Enum.IsDefined(HoverSensitivity))
            HoverSensitivity = HoverSensitivity.Balanced;
        if (!Enum.IsDefined(PositionPreset))
            PositionPreset = IslandPositionPreset.Standard;
        if (!Enum.IsDefined(PositionAnchor))
            PositionAnchor = IslandPositionAnchor.TopCenter;
        if (!Enum.IsDefined(Theme))
            Theme = IslandThemeId.ObsidianGlass;
        if (!Enum.IsDefined(Accent))
            Accent = IslandAccentId.Silver;
    }

    public AppSettings Clone() => new()
    {
        StartWithWindows = StartWithWindows,
        VisibilityMode = VisibilityMode,
        AlwaysOnTop = AlwaysOnTop,
        IsPinned = IsPinned,
        PersistPinState = PersistPinState,
        HoverActivationEnabled = HoverActivationEnabled,
        HoverSensitivity = HoverSensitivity,
        HoverCollapseDelayMs = HoverCollapseDelayMs,
        HoverZoneWidthPx = HoverZoneWidthPx,
        HoverZoneHeightPx = HoverZoneHeightPx,
        HoverHighlightEnabled = HoverHighlightEnabled,
        PetEnabled = PetEnabled,
        KeepAgentPillVisible = KeepAgentPillVisible,
        WalkingPetEnabled = WalkingPetEnabled,
        CheckForUpdates = CheckForUpdates,
        AnnouncedVersion = AnnouncedVersion,
        HideInFullscreen = HideInFullscreen,
        HideInGames = HideInGames,
        RestoreAfterFullscreen = RestoreAfterFullscreen,
        GamingModeEnabled = GamingModeEnabled,
        ClickToExpandEnabled = ClickToExpandEnabled,
        AutoCollapseOnOutsideClick = AutoCollapseOnOutsideClick,
        PositionAnchor = PositionAnchor,
        PositionPreset = PositionPreset,
        TopMarginPx = TopMarginPx,
        HorizontalOffsetPx = HorizontalOffsetPx,
        CompactWidth = CompactWidth,
        CompactHeight = CompactHeight,
        Use24HourClock = Use24HourClock,
        ShowDateInCompact = ShowDateInCompact,
        AnimationsEnabled = AnimationsEnabled,
        ReducedMotion = ReducedMotion,
        AnimationIntensity = AnimationIntensity,
        AnimationSpeed = AnimationSpeed,
        Opacity = Opacity,
        CompactStyle = CompactStyle,
        HomeStyle = HomeStyle,
        Theme = Theme,
        Accent = Accent,
        MediaIntegrationEnabled = MediaIntegrationEnabled,
        CalendarEnabled = CalendarEnabled,
        SystemMonitorEnabled = SystemMonitorEnabled,
        NotificationsEnabled = NotificationsEnabled,
        WindowsNotificationsBridgeEnabled = WindowsNotificationsBridgeEnabled,
        NotificationDurationSeconds = NotificationDurationSeconds,
        SelectedMonitorDeviceName = SelectedMonitorDeviceName,
        AgentIntelligenceEnabled = AgentIntelligenceEnabled,
        AgentEnableClaudeCode = AgentEnableClaudeCode,
        AgentEnableCodex = AgentEnableCodex,
        AgentEnableAntigravity = AgentEnableAntigravity,
        AgentEnableChatGPT = AgentEnableChatGPT,
        AgentNotifyClaudeCode = AgentNotifyClaudeCode,
        AgentNotifyCodex = AgentNotifyCodex,
        AgentNotifyAntigravity = AgentNotifyAntigravity,
        AgentNotifyChatGPT = AgentNotifyChatGPT,
        AgentNotifyOnStart = AgentNotifyOnStart,
        AgentNotifyOnFileEdit = AgentNotifyOnFileEdit,
        AgentNotifyOnTests = AgentNotifyOnTests,
        AgentNotifyOnApproval = AgentNotifyOnApproval,
        AnswerAgentsFromIsland = AnswerAgentsFromIsland,
        AgentNotifyOnCompletion = AgentNotifyOnCompletion,
        AgentHistoryRetentionDays = AgentHistoryRetentionDays,
        ActivityRadarEnabled = ActivityRadarEnabled,
        RadarMonitorBuilds = RadarMonitorBuilds,
        RadarMonitorGit = RadarMonitorGit,
        RadarMonitorDownloads = RadarMonitorDownloads,
        RadarMonitorInstallsAndArchives = RadarMonitorInstallsAndArchives,
        RadarMonitorRenders = RadarMonitorRenders,
        AdaptiveContextEnabled = AdaptiveContextEnabled,
        GamingOverlayStripEnabled = GamingOverlayStripEnabled,
        GamingSuppressNotifications = GamingSuppressNotifications,
        ClipboardMonitoringEnabled = ClipboardMonitoringEnabled,
        DesktopMemoryEnabled = DesktopMemoryEnabled,
        MemoryRecordActivities = MemoryRecordActivities,
        MemoryRecordAgents = MemoryRecordAgents,
        MemoryRecordDownloads = MemoryRecordDownloads,
        DesktopMemoryRetentionDays = DesktopMemoryRetentionDays,
        DesktopMemoryExcludedFolders = DesktopMemoryExcludedFolders,
        DesktopMemoryExcludedApps = DesktopMemoryExcludedApps,
        CommandCentreHotkey = CommandCentreHotkey,
        HotkeyWarningShownFor = HotkeyWarningShownFor,
        SettingsSchemaVersion = SettingsSchemaVersion,
        OnboardingCompleted = OnboardingCompleted,
        ActivePersonaId = ActivePersonaId,
        ContextManualOverride = ContextManualOverride,
        ModuleEnabledStates = new Dictionary<string, bool>(ModuleEnabledStates, StringComparer.OrdinalIgnoreCase),
        ModuleOrder = new List<string>(ModuleOrder),
        CustomAccentHex = CustomAccentHex,
        CornerRadiusScale = CornerRadiusScale,
        FontScale = FontScale,
        WeatherEnabled = WeatherEnabled,
        WeatherLocationQuery = WeatherLocationQuery,
        WeatherTemperatureUnit = WeatherTemperatureUnit,
        BriefingEnabled = BriefingEnabled,
        BriefingShowWeather = BriefingShowWeather,
        BriefingShowCalendar = BriefingShowCalendar,
        BriefingShowTasks = BriefingShowTasks,
        BriefingShowReminders = BriefingShowReminders,
        WorldTimeZones = new List<string>(WorldTimeZones),
        LauncherExcludedFolders = LauncherExcludedFolders,
        ChatGptBrowserBridgeEnabled = ChatGptBrowserBridgeEnabled,
        ChatGptBrowserBridgePort = ChatGptBrowserBridgePort,
        WeeklyRecapEnabled = WeeklyRecapEnabled,
        AmbientCompactShowNextActivity = AmbientCompactShowNextActivity
    };
}
