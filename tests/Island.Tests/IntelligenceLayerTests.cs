using System.IO;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class IntelligenceLayerTests
{
    [Fact]
    public void DesktopActivityRadar_ClassifiesBuildsTestsGitAndDownloadsWithoutFakeProgress()
    {
        using var radar = new DesktopActivityRadarService();

        var buildEvt = new AgentEvent
        {
            Agent = AgentKind.ClaudeCode,
            AgentDisplayName = "Claude Code",
            SessionId = "s1",
            ProjectName = "ISLAND",
            WorkingDirectory = @"C:\src\ISLAND",
            EventType = "PreToolUse",
            State = AgentActivityState.RunningCommands,
            CommandLine = "dotnet build Island.sln -c Release"
        };

        var buildActivity = radar.IngestAgentEvent(buildEvt);
        Assert.NotNull(buildActivity);
        Assert.Equal(DesktopActivityKind.Build, buildActivity!.Kind);
        Assert.Equal(DesktopActivityStatus.Running, buildActivity.Status);
        Assert.Null(buildActivity.ProgressPercent); // Never fabricates percentage

        var testEvt = new AgentEvent
        {
            Agent = AgentKind.OpenAICodex,
            AgentDisplayName = "OpenAI Codex",
            SessionId = "s2",
            ProjectName = "ISLAND",
            EventType = "PostToolUse",
            State = AgentActivityState.RunningTests,
            CommandLine = "dotnet test",
            TestOutcome = "Passed 71/71"
        };
        var testActivity = radar.IngestAgentEvent(testEvt);
        Assert.NotNull(testActivity);
        Assert.Equal(DesktopActivityKind.Tests, testActivity!.Kind);
        Assert.Equal(DesktopActivityStatus.Completed, testActivity.Status);
        Assert.Equal("TESTS PASSED", testActivity.DisplayBadge);

        var gitEvt = new AgentEvent
        {
            Agent = AgentKind.Antigravity,
            AgentDisplayName = "Antigravity",
            SessionId = "s3",
            ProjectName = "DataForge",
            EventType = "PostToolUse",
            State = AgentActivityState.RunningCommands,
            CommandLine = "git push origin main"
        };
        var gitActivity = radar.IngestAgentEvent(gitEvt);
        Assert.NotNull(gitActivity);
        Assert.Equal(DesktopActivityKind.GitPush, gitActivity!.Kind);
        Assert.Equal("GIT PUSHED", gitActivity.DisplayBadge);

        // Downloads watcher simulation: .crdownload -> final file
        var tempZip = @"C:\Users\demo\Downloads\sdk-8.0.zip.crdownload";
        var finalZip = @"C:\Users\demo\Downloads\sdk-8.0.zip";
        var dlStart = radar.HandleDownloadEvent(tempZip, "sdk-8.0.zip.crdownload", completedRename: false);
        Assert.NotNull(dlStart);
        Assert.Equal(DesktopActivityStatus.Running, dlStart!.Status);
        Assert.Equal("DOWNLOADING", dlStart.DisplayBadge);

        var dlDone = radar.HandleDownloadEvent(finalZip, "sdk-8.0.zip", completedRename: true, oldPath: tempZip);
        Assert.NotNull(dlDone);
        Assert.Equal(DesktopActivityStatus.Completed, dlDone!.Status);
        Assert.Equal("DOWNLOADED", dlDone.DisplayBadge);
    }

    [Fact]
    public void AdaptiveContext_SelectsHonestModeWithoutOverridingWhenDisabled()
    {
        var context = new AdaptiveContextService();

        var gaming = context.Evaluate(
            "eldenring", "ELDEN RING",
            isGameFullscreen: true, isVideoFullscreen: false,
            isMediaActivelyPlaying: false, mediaTitle: null,
            Array.Empty<AgentSession>(), Array.Empty<DesktopActivityEvent>(),
            isFocusSessionActive: false, focusLabel: null,
            new SystemMetricsSnapshot { IsGpuAvailable = true, GpuPercent = 94, IsGpuTemperatureAvailable = true, GpuTemperatureCelsius = 76 },
            adaptiveContextEnabled: true);

        Assert.Equal(DesktopContextMode.Gaming, gaming.Mode);
        Assert.True(gaming.SuppressNonCriticalNotifications);
        Assert.Contains("76°C", gaming.SecondaryCue);

        var coding = context.Evaluate(
            "code", "App.xaml.cs - VS Code",
            isGameFullscreen: false, isVideoFullscreen: false,
            isMediaActivelyPlaying: true, mediaTitle: "Lofi",
            new[] { new AgentSession { AgentDisplayName = "Claude Code", ProjectName = "ISLAND", State = AgentActivityState.EditingFiles } },
            Array.Empty<DesktopActivityEvent>(),
            isFocusSessionActive: false, focusLabel: null,
            null,
            adaptiveContextEnabled: true);

        Assert.Equal(DesktopContextMode.Coding, coding.Mode);
        Assert.Contains("Claude Code", coding.PrimarySubject);

        var disabled = context.Evaluate(
            "eldenring", "ELDEN RING",
            isGameFullscreen: true, isVideoFullscreen: false,
            isMediaActivelyPlaying: false, mediaTitle: null,
            Array.Empty<AgentSession>(), Array.Empty<DesktopActivityEvent>(),
            isFocusSessionActive: false, focusLabel: null,
            null,
            adaptiveContextEnabled: false);

        Assert.Equal(DesktopContextMode.Ambient, disabled.Mode);
    }

    [Fact]
    public void AgentCollisionDetector_RequiresEvidenceAndAvoidsSameProjectFalsePositives()
    {
        var detector = new AgentCollisionDetector();
        var now = DateTimeOffset.UtcNow;

        // Different files in same repo -> NO collision warning!
        var sessionA = new AgentSession
        {
            SessionKey = "ClaudeCode:s1",
            Agent = AgentKind.ClaudeCode,
            AgentDisplayName = "Claude Code",
            ProjectName = "ISLAND",
            WorkingDirectory = @"C:\src\ISLAND",
            State = AgentActivityState.EditingFiles,
            ActiveFilePath = @"C:\src\ISLAND\ViewA.cs",
            UpdatedUtc = now
        };
        var sessionB = new AgentSession
        {
            SessionKey = "OpenAICodex:s2",
            Agent = AgentKind.OpenAICodex,
            AgentDisplayName = "OpenAI Codex",
            ProjectName = "ISLAND",
            WorkingDirectory = @"C:\src\ISLAND",
            State = AgentActivityState.EditingFiles,
            ActiveFilePath = @"C:\src\ISLAND\ViewB.cs",
            UpdatedUtc = now
        };

        var noConflict = detector.DetectCollisions(new[] { sessionA, sessionB }, Array.Empty<AgentEvent>(), now);
        Assert.Empty(noConflict);

        // Same file edited concurrently -> Warning emitted with evidence!
        sessionB.ActiveFilePath = @"src\ViewA.cs";
        sessionA.ActiveFilePath = @"C:\src\ISLAND\src\ViewA.cs";
        var conflict = detector.DetectCollisions(new[] { sessionA, sessionB }, Array.Empty<AgentEvent>(), now);
        Assert.Single(conflict);
        Assert.Equal("ConcurrentFileWrite", conflict[0].CollisionType);
        Assert.Contains("ViewA.cs", conflict[0].EvidenceSummary);
    }

    [Fact]
    public void NvGpuTelemetry_ParsesNvidiaSmiOutputAndPerformanceAdvisorFlagsThreshold()
    {
        var csv = "NVIDIA GeForce RTX 5050 Laptop GPU, 87, 89, 7500, 8151, 2420, 94.50";
        var reading = NvGpuTelemetryService.ParseNvidiaSmiCsv(csv);

        Assert.True(reading.Available);
        Assert.Equal("NVIDIA GeForce RTX 5050 Laptop GPU", reading.Name);
        Assert.Equal(87, reading.UtilizationPercent);
        Assert.Equal(89, reading.TemperatureCelsius);
        Assert.Equal(7500, reading.VramUsedMb);
        Assert.Equal(8151, reading.VramTotalMb);
        Assert.Equal(2420, reading.ClockMhz);
        Assert.Equal(94.5, reading.PowerWatts);

        var advisor = new PerformanceAdvisor();
        var obs = advisor.Evaluate(new SystemMetricsSnapshot
        {
            CpuPercent = 45,
            LogicalProcessorCount = 32,
            RamPercent = 91,
            RamUsedBytes = 29UL * 1024 * 1024 * 1024,
            RamTotalBytes = 32UL * 1024 * 1024 * 1024,
            IsGpuAvailable = true,
            GpuName = reading.Name,
            IsGpuTemperatureAvailable = true,
            GpuTemperatureCelsius = 89,
            IsVramAvailable = true,
            VramUsedMb = 7500,
            VramTotalMb = 8151
        });

        Assert.Contains(obs, o => o.Code == "MEM_PRESSURE");
        Assert.Contains(obs, o => o.Code == "GPU_THERMAL");
        Assert.Contains(obs, o => o.Code == "VRAM_HIGH");
    }

    [Fact]
    public void ClipboardIntelligence_DefaultsDisabledAndRedactsSecretsWhenEnabled()
    {
        var settings = AppSettings.Default;
        Assert.False(settings.ClipboardMonitoringEnabled);

        var clip = new ClipboardIntelligenceService();
        Assert.False(clip.IsEnabled);

        // Ignored while opt-in is OFF
        Assert.Null(clip.IngestText("https://github.com/openai"));

        clip.IsEnabled = true;

        var urlEntry = clip.IngestText("https://learn.microsoft.com/en-us/windows/");
        Assert.NotNull(urlEntry);
        Assert.Equal(ClipboardContentKind.Url, urlEntry!.Kind);

        var codeEntry = clip.IngestText("public sealed class Test { public async Task<int> RunAsync() => 1; }");
        Assert.NotNull(codeEntry);
        Assert.Equal(ClipboardContentKind.Code, codeEntry!.Kind);
        Assert.Equal("C#", codeEntry.DetectedLanguageOrFormat);

        var jsonEntry = clip.IngestText("{\"service\":\"ISLAND\",\"ok\":true}");
        Assert.NotNull(jsonEntry);
        Assert.Equal(ClipboardContentKind.StructuredData, jsonEntry!.Kind);

        var errEntry = clip.IngestText("System.NullReferenceException: Object reference not set\n   at Island.App.Main()");
        Assert.NotNull(errEntry);
        Assert.Equal(ClipboardContentKind.ErrorMessage, errEntry!.Kind);

        var secretEntry = clip.IngestText("sk-proj-1234567890abcdefghijklmnop");
        Assert.NotNull(secretEntry);
        Assert.True(secretEntry!.WasRedactedForPrivacy);
        Assert.DoesNotContain("sk-proj", secretEntry.PreviewText);
    }

    [Fact]
    public void DesktopMemoryAndQuickCommand_RespectExclusionsAndRouteQueries()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"island_mem_{Guid.NewGuid():N}.json");
        try
        {
            var memory = new DesktopMemoryService(tempFile);
            memory.Policy = new DesktopMemoryPolicy
            {
                Enabled = true,
                ExcludedFolders = new[] { @"C:\PrivateVault" },
                ExcludedApps = new[] { "KeePass" }
            };

            Assert.False(memory.Record(new DesktopMemoryEntry
            {
                Category = DesktopMemoryCategory.Activity,
                Title = "Private note",
                ProjectDirectory = @"C:\PrivateVault\notes"
            }));

            Assert.False(memory.Record(new DesktopMemoryEntry
            {
                Category = DesktopMemoryCategory.Activity,
                Title = "Vault opened",
                Application = "KeePassXC"
            }));

            Assert.True(memory.Record(new DesktopMemoryEntry
            {
                Category = DesktopMemoryCategory.BuildOrTest,
                Title = "Build succeeded (ISLAND)",
                Summary = "0 errors",
                ProjectName = "ISLAND",
                ProjectDirectory = @"C:\src\ISLAND",
                Outcome = "BUILT"
            }));

            var hits = memory.Query("ISLAND");
            Assert.Single(hits);

            var quick = new QuickCommandService();
            var gpuResult = quick.Evaluate(
                "check gpu temp",
                Array.Empty<AgentSession>(),
                Array.Empty<AgentCollisionWarning>(),
                Array.Empty<DesktopActivityEvent>(),
                memory,
                new SystemMetricsSnapshot
                {
                    IsGpuAvailable = true,
                    GpuName = "RTX 5050",
                    GpuPercent = 24,
                    IsGpuTemperatureAvailable = true,
                    GpuTemperatureCelsius = 51
                },
                Array.Empty<CalendarEventItem>());

            Assert.True(gpuResult.Matched);
            Assert.Contains("51°C", gpuResult.Headline);

            var confirmClear = quick.Evaluate(
                "clear memory",
                Array.Empty<AgentSession>(),
                Array.Empty<AgentCollisionWarning>(),
                Array.Empty<DesktopActivityEvent>(),
                memory,
                SystemMetricsSnapshot.Empty,
                Array.Empty<CalendarEventItem>());
            Assert.True(confirmClear.RequiresConfirmation);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
