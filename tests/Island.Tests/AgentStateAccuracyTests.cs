using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public sealed class AgentStateAccuracyTests : IDisposable
{
    private readonly string _tempDir;

    public AgentStateAccuracyTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "island-accuracy-tests-" + Guid.NewGuid().ToString("N"));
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
    public void Bug1_CompletedTaskTurn_NeverCarries100PercentIntoNextWorkingTurnOrFailure()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h1.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-3);

        // Turn 1: Start -> edit -> Stop (100% Completed)
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreInvocation",
            ReceivedUtc = t0,
            PayloadJson = """{"conversationId":"conv-1","workspacePaths":["C:\\Repos\\DYNAMIC-ISLAND"]}"""
        }, settings);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(5),
            PayloadJson = """{"conversationId":"conv-1","toolCall":{"name":"edit_file","args":{"TargetFile":"Foo.cs"}}}"""
        }, settings);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "Stop",
            ReceivedUtc = t0.AddSeconds(25),
            PayloadJson = """{"conversationId":"conv-1"}"""
        }, settings);

        var done = router.GetSession("Antigravity:conv-1");
        Assert.NotNull(done);
        Assert.Equal(AgentActivityState.Completed, done!.State);
        Assert.Equal(100.0, done.ProgressSnapshot.Percent);

        // Turn 2: Subsequent prompt arrives on the exact same conversationId
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreInvocation",
            ReceivedUtc = t0.AddSeconds(40),
            PayloadJson = """{"conversationId":"conv-1","workspacePaths":["C:\\Repos\\DYNAMIC-ISLAND"]}"""
        }, settings);

        var turn2 = router.GetSession("Antigravity:conv-1");
        Assert.NotNull(turn2);
        Assert.Equal(AgentActivityState.Working, turn2!.State);
        Assert.Equal(2, turn2.TurnIndex);
        Assert.Null(turn2.ProgressPercent);
        Assert.Null(turn2.ProgressSnapshot.Percent);
        Assert.True(turn2.ProgressSnapshot.IsIndeterminate);

        // Turn 1 must be preserved independently in history
        var savedHistory = history.Query(AgentKind.Antigravity);
        Assert.Contains(savedHistory, h => h.SessionKey == "Antigravity:conv-1#turn-1" && h.FinalState == AgentActivityState.Completed);

        // Turn 2 fails: progress must NOT show 100%
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PostToolUseFailure",
            ReceivedUtc = t0.AddSeconds(55),
            PayloadJson = """{"conversationId":"conv-1","error":"Build failed with 1 error"}"""
        }, settings);
        Assert.Equal(AgentActivityState.Failed, turn2.State);
        Assert.Null(turn2.ProgressSnapshot.Percent);
    }

    [Fact]
    public void Bug2_RealHooksTranslateToHumanActions_AndNeverUseProjectNameAsTaskTitle()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h2.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-1);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreInvocation",
            ReceivedUtc = t0,
            PayloadJson = """{"conversationId":"conv-2","workspacePaths":["C:\\Users\\demo\\Desktop\\DYNAMIC-ISLAND"]}"""
        }, settings);

        var s = router.GetSession("Antigravity:conv-2");
        Assert.NotNull(s);
        Assert.Equal("DYNAMIC-ISLAND", s!.ProjectName);
        Assert.DoesNotContain("Working in DYNAMIC-ISLAND", s.TaskTitle, StringComparison.OrdinalIgnoreCase);

        // update_focus carries human-readable task focus
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(3),
            PayloadJson = """{"conversationId":"conv-2","toolCall":{"name":"update_focus","args":{"focus":"Inspecting AgentEventRouter pipeline"}}}"""
        }, settings);
        Assert.Equal("Inspecting AgentEventRouter pipeline", s.LastActionLabel);

        // update_steps carries structured progress numerator/denominator
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(6),
            PayloadJson = """{"conversationId":"conv-2","toolCall":{"name":"update_steps","args":{"steps":[{"title":"Implement state manager","status":"done"},{"title":"Update Mission Control UI","status":"in_progress"},{"title":"Add regression tests","status":"pending"},{"title":"Verify release build","status":"pending"}]}}}"""
        }, settings);
        Assert.Equal(1, s.CompletedSteps);
        Assert.Equal(4, s.TotalSteps);
        Assert.Equal(25.0, s.ProgressSnapshot.Percent);
        Assert.Equal("Update Mission Control UI", s.LastActionLabel);

        // edit_file updates LastActionLabel + ChangedFiles
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(10),
            PayloadJson = """{"conversationId":"conv-2","toolCall":{"name":"edit_file","args":{"TargetFile":"src\\Island.Core\\Intelligence\\AgentPresenceService.cs"}}}"""
        }, settings);
        Assert.Equal("Editing AgentPresenceService.cs", s.LastActionLabel);
        Assert.Contains(s.ChangedFiles, f => f.EndsWith("AgentPresenceService.cs", StringComparison.OrdinalIgnoreCase));

        // run_command running dotnet test produces clear action & test state
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(15),
            PayloadJson = """{"conversationId":"conv-2","toolCall":{"name":"run_command","args":{"CommandLine":"& dotnet test Island.sln -c Release"}}}"""
        }, settings);
        Assert.Equal(AgentActivityState.RunningTests, s.State);
        Assert.Equal("Executing dotnet test", s.LastActionLabel);
        Assert.Contains("Executing dotnet test", s.TestsExecuted);
    }

    [Fact]
    public void Bug3AndBug6_OverviewCounts_SeparateOpenAppsWorkingWaitingAndCompleted()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h3.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow;

        // 3 apps open, 0 active tasks
        router.SyncProcessPresence(new[]
        {
            new AgentProcessPresence("proc:antigravity:101", AgentKind.Antigravity, "Antigravity", 101, null, "Antigravity.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Antigravity", t0.AddMinutes(-5), t0),
            new AgentProcessPresence("proc:codex:102", AgentKind.OpenAICodex, "OpenAI Codex", 102, null, "codex.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Codex", t0.AddMinutes(-4), t0),
            new AgentProcessPresence("proc:claude:103", AgentKind.ClaudeCode, "Claude Code", 103, null, "claude.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Claude", t0.AddMinutes(-2), t0)
        }, t0);

        var c0 = router.GetOverviewCounts(nowUtc: t0);
        Assert.Equal(3, c0.AppsOpenCount);
        Assert.Equal(0, c0.WorkingCount);
        Assert.Equal(0, c0.WaitingCount);
        Assert.Equal("3 APPS OPEN · 0 WORKING", c0.HeaderText);

        // Antigravity working + Codex waiting for approval
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(2),
            PayloadJson = """{"conversationId":"agy-a","workspacePaths":["C:\\DYNAMIC-ISLAND"],"toolCall":{"name":"edit_file","args":{"TargetFile":"App.xaml.cs"}}}"""
        }, settings);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "approval-required",
            ReceivedUtc = t0.AddSeconds(3),
            PayloadJson = """{"session_id":"cdx-w","cwd":"C:\\DYNAMIC-ISLAND","message":"Allow bash command"}"""
        }, settings);

        var c1 = router.GetOverviewCounts(nowUtc: t0.AddSeconds(3));
        Assert.Equal(3, c1.AppsOpenCount);
        Assert.Equal(1, c1.WorkingCount);
        Assert.Equal(1, c1.WaitingCount);
        Assert.Equal("3 APPS OPEN · 1 WORKING · 1 WAITING", c1.HeaderText);

        // Test 5: Antigravity completes task while its OS process stays running -> Completed stays Completed, Working drops to 0
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "Stop",
            ReceivedUtc = t0.AddSeconds(20),
            PayloadJson = """{"conversationId":"agy-a"}"""
        }, settings);
        router.SyncProcessPresence(new[]
        {
            new AgentProcessPresence("proc:antigravity:101", AgentKind.Antigravity, "Antigravity", 101, null, "Antigravity.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Antigravity", t0.AddMinutes(-5), t0.AddSeconds(25)),
            new AgentProcessPresence("proc:codex:102", AgentKind.OpenAICodex, "OpenAI Codex", 102, null, "codex.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Codex", t0.AddMinutes(-4), t0.AddSeconds(25)),
            new AgentProcessPresence("proc:claude:103", AgentKind.ClaudeCode, "Claude Code", 103, null, "claude.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Claude", t0.AddMinutes(-2), t0.AddSeconds(25))
        }, t0.AddSeconds(25));

        var agy = router.GetSession("Antigravity:agy-a");
        Assert.NotNull(agy);
        Assert.Equal(AgentActivityState.Completed, agy!.State);
        Assert.True(agy.IsProcessAlive);

        var c2 = router.GetOverviewCounts(nowUtc: t0.AddSeconds(25));
        Assert.Equal(3, c2.AppsOpenCount);
        Assert.Equal(0, c2.WorkingCount);
        Assert.Equal(1, c2.WaitingCount);
        Assert.Equal(1, c2.CompletedCount);
    }

    [Fact]
    public void Bug3_RecentActivity_NeverShowsCompletedTurnWhileCurrentTurnIsWorking()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h4.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings { DesktopMemoryEnabled = true };
        using var engine = new UnifiedIntelligenceEngine(router, settings, Path.Combine(_tempDir, "mem4.json"));
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-1);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0,
            PayloadJson = """{"conversationId":"conv-r","taskTitle":"Fix Calendar Selection","toolCall":{"name":"edit_file","args":{"TargetFile":"CalendarService.cs"}}}"""
        }, settings);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "Stop",
            ReceivedUtc = t0.AddSeconds(10),
            PayloadJson = """{"conversationId":"conv-r"}"""
        }, settings);

        // Immediately within 5s of completion: shown as Completed card in Active Work, NOT duplicated in Recent Activity preview
        var recentAtCompletion = engine.GetRecentActivity(nowUtc: t0.AddSeconds(15));
        Assert.DoesNotContain(recentAtCompletion, r => r.EntryId == "hist:Antigravity:conv-r");

        // Now Turn 2 starts -> Turn 1 (#turn-1) IS in Recent Activity, Turn 2 (conv-r) is NOT in Recent Activity
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreInvocation",
            ReceivedUtc = t0.AddSeconds(20),
            PayloadJson = """{"conversationId":"conv-r","taskTitle":"Implement Agent Diagnostics"}"""
        }, settings);

        var recentTurn2 = engine.GetRecentActivity(nowUtc: t0.AddSeconds(22));
        Assert.Contains(recentTurn2, r => r.EntryId == "hist:Antigravity:conv-r#turn-1");
        Assert.DoesNotContain(recentTurn2, r => r.EntryId == "hist:Antigravity:conv-r");
    }

    [Fact]
    public void Bug4_RelativeTimestampsAndStaleTimeout_AvoidPrematureIdleAndDetectRealStale()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h5.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-15);

        router.SyncProcessPresence(new[]
        {
            new AgentProcessPresence("proc:antigravity:202", AgentKind.Antigravity, "Antigravity", 202, null, "Antigravity.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Antigravity", t0, t0)
        }, t0);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(10),
            PayloadJson = """{"conversationId":"conv-s","toolCall":{"name":"run_command","args":{"CommandLine":"dotnet publish src/Island.App/Island.App.csproj -c Release"}}}"""
        }, settings);

        var sess = router.GetSession("Antigravity:conv-s");
        Assert.NotNull(sess);
        Assert.Equal("Just now", sess!.GetRelativeLastEventText(t0.AddSeconds(12)));
        Assert.Equal("15 seconds ago", sess.GetRelativeLastEventText(t0.AddSeconds(25)));
        Assert.Equal("2 minutes ago", sess.GetRelativeLastEventText(t0.AddMinutes(2).AddSeconds(10)));

        // After 5 minutes: must NOT be prematurely marked idle/stale while process is running a slow command
        Assert.False(router.EvaluateStaleSessions(t0.AddMinutes(5)));
        Assert.True(sess.IsActivelyWorking);
        Assert.Equal(1, router.GetOverviewCounts().WorkingCount);

        // After 11 minutes (> 10 min process-attached stale threshold): cleanly marked stale & removed from Working count
        Assert.True(router.EvaluateStaleSessions(t0.AddMinutes(11)));
        Assert.True(sess.IsStale);
        Assert.Equal(AgentActivityState.Idle, sess.State);
        Assert.Equal(0, router.GetOverviewCounts().WorkingCount);
    }

    [Fact]
    public void Test7_UnexpectedProcessExitTransitionsToDisconnectedWithoutCorruptingHistory()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h6.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-2);

        router.SyncProcessPresence(new[]
        {
            new AgentProcessPresence("proc:codex:555", AgentKind.OpenAICodex, "OpenAI Codex", 555, null, "codex.exe", "", "C:\\DYNAMIC-ISLAND", "DYNAMIC-ISLAND", "Codex", t0, t0)
        }, t0);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(5),
            PayloadJson = """{"session_id":"cdx-exit","cwd":"C:\\DYNAMIC-ISLAND","tool_name":"Bash","tool_input":{"command":"dotnet test"}}"""
        }, settings);

        var sess = router.GetSession("OpenAICodex:cdx-exit");
        Assert.NotNull(sess);
        Assert.Equal(555, sess!.ProcessId);

        // Process disappears unexpectedly
        Assert.True(router.SyncProcessPresence(Array.Empty<AgentProcessPresence>(), t0.AddSeconds(20)));
        Assert.Equal(AgentActivityState.Disconnected, sess.State);
        Assert.False(sess.IsProcessAlive);
        Assert.Equal(0, router.GetOverviewCounts().WorkingCount);

        var entries = history.Query(AgentKind.OpenAICodex);
        Assert.Contains(entries, e => e.SessionKey == "OpenAICodex:cdx-exit" && e.FinalState == AgentActivityState.Disconnected);
    }

    [Fact]
    public void Bug7_ExpandedDetailsTrackReadModifiedCommandsAndTestsStrictlyFromEvents()
    {
        var history = new AgentHistoryService(Path.Combine(_tempDir, "h7.json"));
        var router = new AgentEventRouter(history);
        var settings = new AppSettings();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-1);

        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0,
            PayloadJson = """{"conversationId":"conv-d","toolCall":{"name":"read_file","args":{"AbsolutePath":"src\\Island.App\\Views\\IslandWindow.xaml.cs"}}}"""
        }, settings);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(4),
            PayloadJson = """{"conversationId":"conv-d","toolCall":{"name":"edit_file","args":{"TargetFile":"src\\Island.Core\\Intelligence\\AgentEventRouter.cs"}}}"""
        }, settings);
        router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            ReceivedUtc = t0.AddSeconds(8),
            PayloadJson = """{"conversationId":"conv-d","toolCall":{"name":"run_command","args":{"CommandLine":"dotnet test Island.sln -c Release"}}}"""
        }, settings);

        var sess = router.GetSession("Antigravity:conv-d");
        Assert.NotNull(sess);
        Assert.Single(sess!.ReadFiles);
        Assert.Single(sess.ChangedFiles);
        Assert.Single(sess.RecentCommands);
        Assert.Contains("Executing dotnet test", sess.TestsExecuted);
        Assert.Equal(3, sess.RecentEvents.Count);
    }
}
