using Island.Core.Activity;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Modules;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public sealed class PlatformCoreV8Tests : IDisposable
{
    private readonly string _tempDir;

    public PlatformCoreV8Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "island-v8-m1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void ModuleRegistry_RespectsDependenciesAndSettingsPersistence()
    {
        var settings = new AppSettings();
        var reg = new ModuleRegistryService(settings);

        Assert.True(reg.GetAll().Count >= 18);
        Assert.False(reg.IsEnabled("clipboard-studio")); // Opt-in privacy default
        Assert.True(reg.IsEnabled("daily-briefing"));

        // Disabling a dependency ("calendar") disables composite dependency query for daily-briefing
        reg.SetEnabled("calendar", false);
        Assert.False(reg.IsEnabled("daily-briefing"));

        reg.SetEnabled("calendar", true);
        reg.SetEnabled("weather", false);
        reg.SyncToSettings(settings);
        Assert.False(settings.WeatherEnabled);
    }

    [Fact]
    public void UnifiedActivityEngine_PrioritizesWaitingAgentsAndPreventsFake100DuringActive()
    {
        using var engine = new UnifiedActivityEngine();
        var t0 = DateTimeOffset.UtcNow;

        // Custom indeterminate active item falsely passed ProgressValue=100 must be clamped to null
        engine.UpsertCustomActivity(new UnifiedActivityItem
        {
            ActivityId = "transfer:1",
            Provider = "File Drop",
            Category = UnifiedActivityCategory.FileTransfer,
            Title = "Copying bundle.zip",
            State = UnifiedActivityState.Active,
            ProgressMode = UnifiedProgressMode.Determinate,
            ProgressValue = 100.0,
            Priority = 75,
            UpdatedUtc = t0
        });

        var waitingAgent = new AgentSession
        {
            SessionKey = "ClaudeCode:s1",
            Agent = AgentKind.ClaudeCode,
            AgentDisplayName = "Claude Code",
            ProjectName = "ISLAND",
            TaskTitle = "Refactor Auth",
            LastActionLabel = "Awaiting approval",
            State = AgentActivityState.WaitingForApproval,
            DetectionMethod = AgentDetectionMethod.HookEvents,
            UpdatedUtc = t0
        };

        var playingMedia = new MediaSessionInfo
        {
            HasActiveSession = true,
            PlaybackState = MediaPlaybackState.Playing,
            Title = "Midnight City",
            Artist = "M83",
            Position = TimeSpan.FromSeconds(45),
            Duration = TimeSpan.FromMinutes(4),
            SourceAppId = "spotify"
        };

        var snapshot = engine.BuildSnapshot(
            new[] { waitingAgent },
            Array.Empty<DownloadItem>(),
            LiveActivitySnapshot.Idle,
            playingMedia,
            nowUtc: t0);

        Assert.Equal(3, snapshot.Count);
        Assert.Equal("agent:ClaudeCode:s1", snapshot[0].ActivityId);
        Assert.Equal(UnifiedActivityState.Waiting, snapshot[0].State);
        Assert.Null(snapshot[1].SafeProgressPercent); // Active item MUST NOT show 100%
    }

    [Fact]
    public void AdaptiveContext_SupportsCreativeWorkAndManualOverride()
    {
        var svc = new AdaptiveContextService();

        var figma = svc.Evaluate(
            "figma", "Dashboard v8", false, false, false, null,
            Array.Empty<AgentSession>(), Array.Empty<DesktopActivityEvent>(), false, null, null);
        Assert.Equal(DesktopContextMode.Creative, figma.Mode);

        var excel = svc.Evaluate(
            "excel", "Q4 Budget.xlsx", false, false, false, null,
            Array.Empty<AgentSession>(), Array.Empty<DesktopActivityEvent>(), false, null, null);
        Assert.Equal(DesktopContextMode.Work, excel.Mode);

        var forcedStudy = svc.Evaluate(
            "excel", "Q4 Budget.xlsx", false, false, false, null,
            Array.Empty<AgentSession>(), Array.Empty<DesktopActivityEvent>(), false, null, null,
            adaptiveContextEnabled: true,
            manualOverride: DesktopContextMode.StudyFocus);
        Assert.Equal(DesktopContextMode.StudyFocus, forcedStudy.Mode);
    }

    [Fact]
    public void SettingsService_FreshProfileStillNeedsTheWelcomeTour()
    {
        var path = Path.Combine(_tempDir, "fresh-settings.json");

        var first = new SettingsService(path);
        Assert.True(first.WasFirstRunCreated);
        Assert.False(first.Current.OnboardingCompleted);
        Assert.False(first.Current.ChatGptBrowserBridgeEnabled);
        Assert.False(first.Current.DesktopMemoryEnabled);

        // Closed before finishing: the next start must still offer it
        Assert.False(new SettingsService(path).Current.OnboardingCompleted);
    }

    [Fact]
    public void SettingsService_MigratesLegacyV7SettingsWithoutLosingUserPreferences()
    {
        var path = Path.Combine(_tempDir, "legacy-v7-settings.json");
        File.WriteAllText(path, """
        {
          "StartWithWindows": true,
          "CompactWidth": 212,
          "Use24HourClock": false,
          "ClipboardMonitoringEnabled": true,
          "AgentEnableCodex": false
        }
        """);

        var svc = new SettingsService(path);
        Assert.Equal(7, svc.LoadedSchemaVersion);
        Assert.False(svc.WasFirstRunCreated);
        Assert.True(svc.Current.StartWithWindows);
        Assert.Equal(212, svc.Current.CompactWidth);
        Assert.False(svc.Current.Use24HourClock);
        Assert.True(svc.Current.ClipboardMonitoringEnabled);
        Assert.False(svc.Current.AgentEnableCodex);
        Assert.True(svc.Current.DesktopMemoryEnabled); // history was on before the setting existed
        Assert.True(svc.Current.OnboardingCompleted);
        Assert.Equal(11, svc.Current.SettingsSchemaVersion);
    }
}
