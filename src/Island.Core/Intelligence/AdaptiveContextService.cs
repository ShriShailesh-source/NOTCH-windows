using Island.Core.Models;

namespace Island.Core.Intelligence;

/// <summary>
/// Combines foreground application signals, desktop activities, active coding agents,
/// active media playback, fullscreen gaming detection, and optional user focus mode
/// to compute non-intrusive context hints for the Dynamic Island.
/// Never auto-opens expanded panels over the user's workspace.
/// </summary>
public sealed class AdaptiveContextService
{
    private static readonly HashSet<string> CodingProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "devenv", "code", "cursor", "windsurf", "rider64", "idea64", "pycharm64",
        "antigravity", "windowsterminal", "wt", "pwsh", "powershell", "cmd", "codex", "claude"
    };

    private static readonly HashSet<string> MeetingProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "teams", "ms-teams", "zoom", "webex", "slack", "discord"
    };

    private static readonly HashSet<string> StudyProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "notion", "obsidian", "onenote", "anki", "acrobat", "msedge", "chrome"
    };

    private static readonly HashSet<string> CreativeProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "photoshop", "illustrator", "afterfx", "premiere", "resolve", "blender", "figma", "gimp-2.10", "krita", "lightroom"
    };

    private static readonly HashSet<string> WorkProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "winword", "excel", "powerpnt", "outlook", "olk", "onenote", "notion"
    };

    public AdaptiveContextSnapshot Current { get; private set; } = new();

    public AdaptiveContextSnapshot Evaluate(
        string foregroundProcessName,
        string foregroundWindowTitle,
        bool isGameFullscreen,
        bool isVideoFullscreen,
        bool isMediaActivelyPlaying,
        string? mediaTitle,
        IReadOnlyList<AgentSession> activeSessions,
        IReadOnlyList<DesktopActivityEvent> activeRadarActivities,
        bool isFocusSessionActive,
        string? focusLabel,
        SystemMetricsSnapshot? metrics,
        bool adaptiveContextEnabled = true,
        DesktopContextMode? manualOverride = null)
    {
        var proc = (foregroundProcessName ?? string.Empty).Trim();
        var title = (foregroundWindowTitle ?? string.Empty).Trim();

        if (manualOverride.HasValue && manualOverride.Value != DesktopContextMode.Ambient)
        {
            var ov = new AdaptiveContextSnapshot
            {
                Mode = manualOverride.Value,
                ModeLabel = FormatModeLabel(manualOverride.Value),
                Reason = "Manually selected workspace context",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = FormatModeLabel(manualOverride.Value),
                SecondaryCue = "Manual override",
                SuppressNonCriticalNotifications = manualOverride.Value is DesktopContextMode.StudyFocus or DesktopContextMode.Gaming or DesktopContextMode.Meeting,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = ov;
            return ov;
        }

        if (!adaptiveContextEnabled)
        {
            var disabled = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Ambient,
                ModeLabel = "Standard",
                Reason = "Adaptive context disabled",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = disabled;
            return disabled;
        }

        // 1. Gaming / Exclusive Fullscreen priority
        if (isGameFullscreen)
        {
            var gpuCue = metrics is { IsGpuAvailable: true, IsGpuTemperatureAvailable: true }
                ? $"GPU {metrics.GpuTemperatureCelsius:F0}°C · {metrics.GpuPercent:F0}%"
                : metrics is { IsGpuAvailable: true }
                    ? $"GPU {metrics.GpuPercent:F0}%"
                    : "Performance Telemetry";

            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Gaming,
                ModeLabel = "Gaming",
                Reason = "Fullscreen game detected",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = string.IsNullOrWhiteSpace(proc) ? "Game" : proc,
                SecondaryCue = gpuCue,
                SuppressNonCriticalNotifications = true,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 2. Explicit Study / Focus timer active
        if (isFocusSessionActive)
        {
            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.StudyFocus,
                ModeLabel = "Study Focus",
                Reason = "Focus session active",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = string.IsNullOrWhiteSpace(focusLabel) ? "Focus Session" : focusLabel,
                SecondaryCue = isMediaActivelyPlaying ? mediaTitle : "Distraction-reduced",
                SuppressNonCriticalNotifications = true,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 3. Meeting detection (genuine meeting window keywords in Teams/Zoom/Browser)
        if (IsLikelyMeeting(proc, title))
        {
            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Meeting,
                ModeLabel = "Meeting",
                Reason = "Active meeting window detected",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = string.IsNullOrWhiteSpace(proc) ? "Meeting" : proc,
                SecondaryCue = string.IsNullOrWhiteSpace(title) ? "Call active" : Truncate(title, 40),
                SuppressNonCriticalNotifications = true,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 4. Active Downloads
        var activeDownload = activeRadarActivities.FirstOrDefault(a =>
            a.Kind == DesktopActivityKind.Download && a.IsActive);
        if (activeDownload != null)
        {
            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Downloading,
                ModeLabel = "Downloading",
                Reason = "Active download in Downloads folder",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = activeDownload.Title,
                SecondaryCue = activeDownload.Subtitle,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 5. Coding context (active AI coding agent, build/test activity, or IDE in foreground)
        var liveAgent = activeSessions.FirstOrDefault(s =>
            s.IsActive || s.State == AgentActivityState.WaitingForApproval || s.State == AgentActivityState.WaitingForUserInput);
        var activeBuild = activeRadarActivities.FirstOrDefault(a =>
            a.IsActive && (a.Kind is DesktopActivityKind.Build or DesktopActivityKind.Tests or DesktopActivityKind.Compilation));

        if (liveAgent != null || activeBuild != null || CodingProcessNames.Contains(proc))
        {
            string subject = liveAgent != null
                ? $"{liveAgent.AgentDisplayName} · {liveAgent.ProjectName}"
                : activeBuild != null
                    ? activeBuild.Title
                    : string.IsNullOrWhiteSpace(title) ? proc : Truncate(title, 36);

            string? cue = activeBuild != null
                ? activeBuild.DisplayBadge
                : liveAgent != null
                    ? liveAgent.CompactStatusText
                    : "Workspace";

            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Coding,
                ModeLabel = "Coding",
                Reason = liveAgent != null ? "Active coding agent" : activeBuild != null ? "Build/test running" : $"Foreground IDE ({proc})",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = subject,
                SecondaryCue = cue,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 6. Media actively playing
        if (isMediaActivelyPlaying)
        {
            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Media,
                ModeLabel = "Media",
                Reason = isVideoFullscreen ? "Fullscreen media playback" : "Active audio playback",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = string.IsNullOrWhiteSpace(mediaTitle) ? "Now Playing" : mediaTitle,
                SecondaryCue = "Playing",
                SuppressNonCriticalNotifications = isVideoFullscreen,
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 7. Creative tools (design, video editing, 3D, UI tools)
        if (CreativeProcessNames.Contains(proc))
        {
            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Creative,
                ModeLabel = "Creative",
                Reason = $"Creative application active ({proc})",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = string.IsNullOrWhiteSpace(title) ? proc : Truncate(title, 38),
                SecondaryCue = "Creative Studio",
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 8. Study / reading hints (Obsidian/Notion/PDF)
        if (StudyProcessNames.Contains(proc) && IsLikelyStudyTitle(proc, title))
        {
            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.StudyFocus,
                ModeLabel = "Study",
                Reason = $"Study workspace ({proc})",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = string.IsNullOrWhiteSpace(title) ? proc : Truncate(title, 38),
                SecondaryCue = "Focus ready",
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        // 9. Office / Work suite
        if (WorkProcessNames.Contains(proc))
        {
            var snap = new AdaptiveContextSnapshot
            {
                Mode = DesktopContextMode.Work,
                ModeLabel = "Work",
                Reason = $"Productivity application active ({proc})",
                ForegroundAppName = proc,
                ForegroundWindowTitle = title,
                PrimarySubject = string.IsNullOrWhiteSpace(title) ? proc : Truncate(title, 38),
                SecondaryCue = "Work Context",
                EvaluatedAtUtc = DateTimeOffset.UtcNow
            };
            Current = snap;
            return snap;
        }

        var ambient = new AdaptiveContextSnapshot
        {
            Mode = DesktopContextMode.Ambient,
            ModeLabel = "Ambient",
            Reason = "Desktop idle",
            ForegroundAppName = proc,
            ForegroundWindowTitle = title,
            EvaluatedAtUtc = DateTimeOffset.UtcNow
        };
        Current = ambient;
        return ambient;
    }

    private static bool IsLikelyMeeting(string proc, string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;

        if (MeetingProcessNames.Contains(proc) &&
            (title.Contains("Meeting", StringComparison.OrdinalIgnoreCase)
             || title.Contains("Call", StringComparison.OrdinalIgnoreCase)
             || title.Contains("Zoom", StringComparison.OrdinalIgnoreCase)
             || title.Contains("Huddle", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return title.Contains("Meet - ", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Google Meet", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Zoom Meeting", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLikelyStudyTitle(string proc, string title)
    {
        if (proc.Equals("obsidian", StringComparison.OrdinalIgnoreCase)
            || proc.Equals("notion", StringComparison.OrdinalIgnoreCase)
            || proc.Equals("anki", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return title.Contains(".pdf", StringComparison.OrdinalIgnoreCase)
            || title.Contains("lecture", StringComparison.OrdinalIgnoreCase)
            || title.Contains("paper", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatModeLabel(DesktopContextMode mode) => mode switch
    {
        DesktopContextMode.StudyFocus => "Study",
        DesktopContextMode.Coding => "Coding",
        DesktopContextMode.Gaming => "Gaming",
        DesktopContextMode.Meeting => "Meeting",
        DesktopContextMode.Media => "Media",
        DesktopContextMode.Downloading => "Downloading",
        DesktopContextMode.Work => "Work",
        DesktopContextMode.Creative => "Creative",
        _ => "Ambient"
    };

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..(max - 1)] + "…";
}
