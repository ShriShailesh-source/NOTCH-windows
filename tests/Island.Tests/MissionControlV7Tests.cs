using Island.Core.Intelligence;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

public class MissionControlV7Tests : IDisposable
{
    private readonly string _tempDir;

    public MissionControlV7Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"island-v7-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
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

    [Fact]
    public void MultiAgent_AndMultiTaskSameProject_NeverCollapse()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h1.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var now = DateTimeOffset.UtcNow;

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = now,
            PayloadJson = """{"conversationId":"agy-1","workspacePaths":["C:\\Repos\\DataForge"],"taskTitle":"Implementing Agent Detection"}"""
        }, settings);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = now.AddSeconds(1),
            PayloadJson = """{"session_id":"codex-1","cwd":"C:\\Repos\\DataForge","task_title":"Running Backend Tests","tool_name":"Bash","tool_input":{"command":"pytest"}}"""
        }, settings);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = now.AddSeconds(2),
            PayloadJson = """{"session_id":"codex-2","cwd":"C:\\Repos\\DataForge","task_title":"Fixing Schema Migration","tool_name":"Edit","tool_input":{"file_path":"schema.sql"}}"""
        }, settings);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            ReceivedUtc = now.AddSeconds(3),
            PayloadJson = """{"session_id":"claude-1","cwd":"C:\\Repos\\ISLAND","tool_name":"Edit","tool_input":{"file_path":"App.xaml.cs"}}"""
        }, settings);

        var active = router.GetSessionsSnapshot().Where(s => s.HasConfirmedTaskActivity).ToList();
        Assert.Equal(4, active.Count);
        Assert.Contains(active, s => s.SessionKey == "OpenAICodex:codex-1" && s.TaskTitle == "Running Backend Tests");
        Assert.Contains(active, s => s.SessionKey == "OpenAICodex:codex-2" && s.TaskTitle == "Fixing Schema Migration");
    }

    [Fact]
    public void EventAggregation_DeduplicatesPlanningNoiseAndSummarizesMultipleFileEdits()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h2.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);

        // Consecutive generic planning events (PreInvocation/PostInvocation)
        for (int i = 0; i < 4; i++)
        {
            router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "antigravity",
                HookEvent = i % 2 == 0 ? "PreInvocation" : "PostInvocation",
                ReceivedUtc = t0.AddSeconds(i * 2),
                PayloadJson = """{"conversationId":"agy-plan","workspacePaths":["C:\\Repos\\ISLAND"]}"""
            }, settings);
        }

        // Edit 4 distinct files
        string[] files = { "A.cs", "B.cs", "C.cs", "D.cs" };
        for (int i = 0; i < files.Length; i++)
        {
            router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = "antigravity",
                HookEvent = "PreToolUse",
                ReceivedUtc = t0.AddSeconds(20 + i * 2),
                PayloadJson = $"{{\"conversationId\":\"agy-plan\",\"workspacePaths\":[\"C:\\\\Repos\\\\ISLAND\"],\"toolCall\":{{\"name\":\"replace_file_content\",\"args\":{{\"TargetFile\":\"{files[i]}\"}}}}}}"
            }, settings);
        }

        var sess = router.GetSession("Antigravity:agy-plan");
        Assert.NotNull(sess);
        Assert.Equal(8, sess!.RecentEvents.Count);
        Assert.Equal(3, sess.RawEventsSuppressedCount);
        Assert.Equal("Editing 4 files", sess.SummarizedActivity);
        Assert.Equal("Editing D.cs", sess.LastActionLabel);
        Assert.DoesNotContain("Thinking / planning next step", sess.SummarizedActivity);
        Assert.Contains("Edited 4 files", sess.CompletedMilestones);

        // Consecutive redundant planning events must NOT flood the persisted timeline
        var timeline = router.GetTimelineSnapshot(AgentKind.Antigravity);
        Assert.Equal(5, timeline.Count); // 1 planning + 4 edits (3 redundant planning events suppressed)
    }

    [Fact]
    public void TaskProgress_MissingDenominatorStaysIndeterminate_AndKnownDenominatorComputesConservativeEta()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h3.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddSeconds(-40);

        // Session 1: No denominator -> indeterminate + "Completion time unavailable"
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0,
            PayloadJson = """{"session_id":"cx-indet","cwd":"C:\\Repos\\DataForge","tool_name":"Bash","tool_input":{"command":"pytest"}}"""
        }, settings);

        var indet = router.GetSession("OpenAICodex:cx-indet")!;
        Assert.Null(indet.ProgressPercent);
        Assert.True(indet.ProgressSnapshot.IsIndeterminate);
        Assert.Equal("Completion time unavailable", indet.CompletionEstimateText);

        // Session 2: Explicit completed/total steps after 40s -> exact 50% and conservative (est.) ETA
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "SessionStart",
            ReceivedUtc = t0,
            PayloadJson = """{"session_id":"cl-prog","cwd":"C:\\Repos\\ISLAND","task_title":"Implementing Pipeline"}"""
        }, settings);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PostToolUse",
            ReceivedUtc = t0.AddSeconds(40),
            PayloadJson = """{"session_id":"cl-prog","cwd":"C:\\Repos\\ISLAND","completed_steps":5,"total_steps":10,"remaining_milestones":["Run full tests","Package zip"]}"""
        }, settings);

        var prog = router.GetSession("ClaudeCode:cl-prog")!;
        Assert.Equal(50.0, prog.ProgressPercent);
        Assert.False(prog.ProgressSnapshot.IsIndeterminate);
        Assert.Contains("(est.)", prog.CompletionEstimateText);
        Assert.Equal(2, prog.RemainingMilestones.Count);

        // Session completion sets 100%, Completed milestone, and populates RecentActivity
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "Stop",
            ReceivedUtc = t0.AddSeconds(55),
            PayloadJson = """{"session_id":"cl-prog","cwd":"C:\\Repos\\ISLAND"}"""
        }, settings);

        Assert.Equal(100.0, prog.ProgressPercent);
        Assert.Equal(AgentActivityState.Completed, prog.State);
        Assert.True(prog.IsRecentlyCompleted(t0.AddSeconds(60)));
        Assert.False(prog.IsRecentlyCompleted(t0.AddSeconds(90)));
        Assert.Empty(prog.RemainingMilestones);
    }

    [Fact]
    public void TaskFailureAndWaitingForInput_SurfaceDistinctStatesCleanly()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h4.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings { DesktopMemoryEnabled = true };
        var engine = new UnifiedIntelligenceEngine(router, settings, Path.Combine(_tempDir, "m4.json"));
        var now = DateTimeOffset.UtcNow;

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "Notification",
            ReceivedUtc = now,
            PayloadJson = """{"session_id":"cl-wait","cwd":"C:\\Repos\\ISLAND","notification_type":"idle_prompt"}"""
        }, settings);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "Stop",
            ReceivedUtc = now.AddSeconds(2),
            PayloadJson = """{"session_id":"cx-fail","cwd":"C:\\Repos\\ISLAND","status":"failed","error":"Unit test suite exited with code 1"}"""
        }, settings);

        var waiting = router.GetSession("ClaudeCode:cl-wait")!;
        Assert.Equal(AgentActivityState.WaitingForUserInput, waiting.State);
        Assert.True(waiting.NeedsAttention);

        var failed = router.GetSession("OpenAICodex:cx-fail")!;
        Assert.Equal(AgentActivityState.Failed, failed.State);
        Assert.True(failed.NeedsAttention);

        var recent = engine.GetRecentActivity(new RecentActivityFilter(Category: RecentActivityCategory.AgentTasks), nowUtc: now.AddSeconds(5));
        Assert.Contains(recent, r => r.IsFailure && r.OutcomeSummary.Contains("exited with code 1"));
    }

    [Fact]
    public void Downloads_TracksConcurrentSpeedEtaUnknownSizeCompletionCancellationAndInterruption()
    {
        var dlService = new DownloadActivityService(() => "Chrome", _ => "github.com");
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);

        // 1. Download with known total size -> real speed & ETA
        var d1Path = Path.Combine(_tempDir, "Windows_Installer.iso.crdownload");
        dlService.ReportApplicationDownload(d1Path, "Windows_Installer.iso", "Chrome", 10_000_000, 100_000_000, DownloadStatus.Downloading, "https://github.com/secret?token=abc", nowUtc: t0);
        var d1 = dlService.ReportApplicationDownload(d1Path, "Windows_Installer.iso", "Chrome", 30_000_000, 100_000_000, DownloadStatus.Downloading, "https://github.com/secret?token=abc", nowUtc: t0.AddSeconds(2));

        Assert.NotNull(d1);
        Assert.Equal(30.0, d1!.ProgressPercent);
        Assert.Equal("github.com", d1.SafeDomain); // Query/token stripped strictly
        Assert.NotNull(d1.SpeedBytesPerSecond);
        Assert.NotNull(d1.EstimatedRemaining);
        Assert.Contains("remaining", d1.FormattedSpeedAndEta);

        // 2. Concurrent download with unknown total size -> Progress unavailable
        var d2Path = Path.Combine(_tempDir, "assets.zip.crdownload");
        dlService.HandleFileActivity(d2Path, "assets.zip.crdownload", 5_000_000, isPartialOverride: true, nowUtc: t0.AddSeconds(1));
        var d2 = dlService.HandleFileActivity(d2Path, "assets.zip.crdownload", 8_000_000, isPartialOverride: true, nowUtc: t0.AddSeconds(2));

        Assert.Equal(2, dlService.GetActiveDownloads().Count);
        Assert.Null(d2!.ProgressPercent);
        Assert.Contains("Progress unavailable", d2.FormattedSpeedAndEta);

        // 3. Complete download 1 via rename
        var d1Final = Path.Combine(_tempDir, "Windows_Installer.iso");
        var completed = dlService.HandleFileRenamed(d1Path, d1Final, "Windows_Installer.iso", 100_000_000, t0.AddSeconds(10));
        Assert.Equal(DownloadStatus.Completed, completed!.Status);
        Assert.Equal(100.0, completed.ProgressPercent);

        // 4. Cancel download 2 via deletion before completion
        var cancelled = dlService.HandleFileDeleted(d2Path, t0.AddSeconds(12));
        Assert.Equal(DownloadStatus.Cancelled, cancelled!.Status);
        Assert.Empty(dlService.GetActiveDownloads());

        // 5. Interrupted stalled download + non-download transient filter + restart scan
        var d3Path = Path.Combine(_tempDir, "stalled.part");
        File.WriteAllBytes(d3Path, new byte[4096]);
        dlService.ScanExistingPartialDownloads(_tempDir, t0.AddSeconds(15));
        Assert.Single(dlService.GetActiveDownloads());

        // Transient single write to a normal file must NOT become a confirmed download
        dlService.HandleFileActivity(Path.Combine(_tempDir, "notes.txt"), "notes.txt", 128, isPartialOverride: false, nowUtc: t0.AddSeconds(16));
        Assert.Single(dlService.GetActiveDownloads());

        bool stalledDetected = dlService.RefreshActiveDownloads(t0.AddSeconds(45), TimeSpan.FromSeconds(25));
        Assert.True(stalledDetected);
        Assert.Contains(dlService.GetRecentDownloads(), d => d.Status == DownloadStatus.Interrupted && d.FileName == "stalled");
    }

    [Fact]
    public void SystemActivityAndRecentHistory_GroupOperationsAndApplyFiltersCleanly()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h5.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var engine = new UnifiedIntelligenceEngine(router, settings, Path.Combine(_tempDir, "m5.json"));
        var now = DateTimeOffset.UtcNow;

        // Emit build + test + git events that would otherwise spam radar
        var eBuildRun = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = now.AddSeconds(-30),
            PayloadJson = """{"session_id":"cx-sys","cwd":"C:\\Repos\\ISLAND","tool_name":"Bash","tool_input":{"command":"dotnet build Island.sln"}}"""
        }, settings)!;
        engine.OnAgentEventIngested(eBuildRun);

        var eBuildDone = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PostToolUse",
            ReceivedUtc = now.AddSeconds(-20),
            PayloadJson = """{"session_id":"cx-sys","cwd":"C:\\Repos\\ISLAND","tool_name":"Bash","tool_input":{"command":"dotnet build Island.sln"},"tool_response":{"exit_code":0}}"""
        }, settings)!;
        engine.OnAgentEventIngested(eBuildDone);

        var sysGroups = engine.GetGroupedSystemActivity();
        var buildGroup = Assert.Single(sysGroups, g => g.CategoryBadge == "BUILD");
        Assert.Contains("Build succeeded", buildGroup.Headline);
        Assert.NotEmpty(buildGroup.Details);

        // Downloads also flow into RecentActivity with Download category filter
        engine.Downloads.ReportApplicationDownload(
            Path.Combine(_tempDir, "pkg.zip"),
            "pkg.zip",
            "Edge",
            1024,
            1024,
            DownloadStatus.Completed,
            nowUtc: now.AddSeconds(-10));

        var dlOnly = engine.GetRecentActivity(new RecentActivityFilter(Category: RecentActivityCategory.Downloads), nowUtc: now);
        Assert.Single(dlOnly);
        Assert.Equal("pkg.zip", dlOnly[0].Title);
    }
}
