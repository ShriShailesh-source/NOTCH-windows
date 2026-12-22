using System.Text.Json;
using Island.Core.Intelligence;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

public class IntelligenceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AgentHistoryService _history;
    private readonly AgentEventRouter _router;
    private readonly AppSettings _settings;

    public IntelligenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"IslandIntelTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _history = new AgentHistoryService(Path.Combine(_tempDir, "agent-history.json"));
        _router = new AgentEventRouter(_history);
        _settings = AppSettings.Default;
        _settings.AgentNotifyOnFileEdit = true;
    }

    [Fact]
    public void ClaudeCode_SessionDetectionAndFileEditAndCompletion()
    {
        var start = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "SessionStart",
            IsSimulated = true,
            PayloadJson = "{\"session_id\":\"c1\",\"cwd\":\"C:\\\\Projects\\\\DataForge\"}"
        }, _settings);

        Assert.NotNull(start);
        Assert.Equal(AgentActivityState.Initialising, start!.State);
        Assert.Equal("DataForge", start.ProjectName);

        var edit = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(1),
            PayloadJson = "{\"session_id\":\"c1\",\"cwd\":\"C:\\\\Projects\\\\DataForge\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"src/Engine.cs\"}}"
        }, _settings);

        Assert.Equal(AgentActivityState.EditingFiles, edit!.State);
        Assert.Equal("src/Engine.cs", edit.FilePath);

        var stop = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "Stop",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(5),
            PayloadJson = "{\"session_id\":\"c1\",\"cwd\":\"C:\\\\Projects\\\\DataForge\"}"
        }, _settings);

        Assert.Equal(AgentActivityState.Completed, stop!.State);
        var session = _router.GetSession("ClaudeCode:c1");
        Assert.NotNull(session);
        Assert.False(session!.IsActive);
        Assert.NotNull(session.EndedUtc);
    }

    [Fact]
    public void Codex_DetectsApplyPatchTestsApprovalAndFailure()
    {
        var patch = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            PayloadJson = "{\"session_id\":\"x1\",\"cwd\":\"C:\\\\Repo\\\\ISLAND\",\"tool_name\":\"apply_patch\",\"tool_input\":{\"file_path\":\"App.xaml.cs\"}}"
        }, _settings);
        Assert.Equal(AgentKind.OpenAICodex, patch!.Agent);
        Assert.Equal(AgentActivityState.EditingFiles, patch.State);

        var testRun = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PostToolUse",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(1),
            PayloadJson = "{\"session_id\":\"x1\",\"cwd\":\"C:\\\\Repo\\\\ISLAND\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"dotnet test Island.sln\"},\"tool_response\":{\"exit_code\":0}}"
        }, _settings);
        Assert.Equal(AgentActivityState.RunningTests, testRun!.State);
        Assert.Equal("Passed", testRun.TestOutcome);

        var approval = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PermissionRequest",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(2),
            PayloadJson = "{\"session_id\":\"x1\",\"cwd\":\"C:\\\\Repo\\\\ISLAND\",\"message\":\"Allow shell command\"}"
        }, _settings);
        Assert.Equal(AgentActivityState.WaitingForApproval, approval!.State);

        var failed = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PostToolUse",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(3),
            PayloadJson = "{\"session_id\":\"x1\",\"cwd\":\"C:\\\\Repo\\\\ISLAND\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"dotnet test\"},\"tool_response\":{\"exit_code\":1},\"error\":\"2 assertions failed\"}"
        }, _settings);
        Assert.Equal(AgentActivityState.Failed, failed!.State);
        Assert.Equal("Failed (exit 1)", failed.TestOutcome);
    }

    [Fact]
    public void MultipleConcurrentSessions_PrioritizesApprovalRequests()
    {
        _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            PayloadJson = "{\"session_id\":\"cx-1\",\"cwd\":\"C:\\\\Work\\\\ISLAND\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"A.cs\"}}"
        }, _settings);

        _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "Notification",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(1),
            PayloadJson = "{\"session_id\":\"cl-1\",\"cwd\":\"C:\\\\Work\\\\DataForge\",\"notification_type\":\"permission_prompt\",\"message\":\"Approve Bash\"}"
        }, _settings);

        var all = _router.GetSessionsSnapshot();
        Assert.Equal(2, all.Count);
        var primary = _router.GetPrimarySession();
        Assert.NotNull(primary);
        Assert.Equal("cl-1", primary!.SessionId);
        Assert.Equal(AgentActivityState.WaitingForApproval, primary.State);
    }

    [Fact]
    public void DisconnectedSession_SetsDisconnectedState()
    {
        _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "SessionStart",
            IsSimulated = true,
            PayloadJson = "{\"session_id\":\"d1\",\"cwd\":\"C:\\\\Repo\"}"
        }, _settings);

        var end = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "SessionEnd",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(2),
            PayloadJson = "{\"session_id\":\"d1\",\"cwd\":\"C:\\\\Repo\"}"
        }, _settings);

        Assert.Equal(AgentActivityState.Disconnected, end!.State);
        Assert.False(_router.GetSession("ClaudeCode:d1")!.IsActive);
    }

    [Fact]
    public void DuplicateEventsWithinWindow_AreDroppedAndNotificationGroupingApplies()
    {
        var notifications = new List<AgentNotification>();
        _router.NotificationReady += (_, n) => notifications.Add(n);

        var t0 = DateTimeOffset.UtcNow;
        var ev1 = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = t0,
            PayloadJson = "{\"session_id\":\"dup1\",\"cwd\":\"C:\\\\Repo\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"A.cs\"}}"
        }, _settings);

        // Exact duplicate within 100ms
        var ev2 = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = t0.AddMilliseconds(100),
            PayloadJson = "{\"session_id\":\"dup1\",\"cwd\":\"C:\\\\Repo\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"A.cs\"}}"
        }, _settings);

        // Different file within 2s -> should update session, but notification is grouped (8s cooldown)
        var ev3 = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = t0.AddSeconds(2),
            PayloadJson = "{\"session_id\":\"dup1\",\"cwd\":\"C:\\\\Repo\",\"tool_name\":\"Edit\",\"tool_input\":{\"file_path\":\"B.cs\"}}"
        }, _settings);

        Assert.NotNull(ev1);
        Assert.Null(ev2);
        Assert.NotNull(ev3);
        Assert.Single(notifications);
    }

    [Fact]
    public void EventOrdering_EnforcesMonotonicUpdatedTimestamp()
    {
        var later = DateTimeOffset.UtcNow.AddSeconds(10);
        var earlier = DateTimeOffset.UtcNow;

        _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = later,
            PayloadJson = "{\"session_id\":\"ord1\",\"cwd\":\"C:\\\\Repo\",\"tool_name\":\"Read\"}"
        }, _settings);

        _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = earlier,
            PayloadJson = "{\"session_id\":\"ord1\",\"cwd\":\"C:\\\\Repo\",\"tool_name\":\"Edit\"}"
        }, _settings);

        var s = _router.GetSession("ClaudeCode:ord1")!;
        Assert.Equal(later, s.UpdatedUtc);
    }

    [Fact]
    public void ActivityHistory_PersistsFiltersAndRecoversInterruptedSessionsAfterRestart()
    {
        var histPath = Path.Combine(_tempDir, "restart-history.json");
        var h1 = new AgentHistoryService(histPath);
        var r1 = new AgentEventRouter(h1);

        r1.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            PayloadJson = "{\"session_id\":\"rec1\",\"cwd\":\"C:\\\\Projects\\\\Alpha\",\"tool_name\":\"Edit\"}"
        }, _settings);

        // Simulate ISLAND restart by loading a fresh AgentHistoryService from the same file
        var h2 = new AgentHistoryService(histPath);
        var all = h2.Query();
        Assert.Single(all);
        Assert.Equal(AgentActivityState.Disconnected, all[0].FinalState);

        var filtered = h2.Query(AgentKind.ClaudeCode, "Alpha");
        Assert.Single(filtered);
        Assert.Empty(h2.Query(AgentKind.OpenAICodex));

        h2.ClearHistory();
        Assert.Empty(h2.Query());
    }

    [Fact]
    public void HookInstaller_SafelyMergesAndRemovesHooksWithoutClobberingUserSettings()
    {
        var claudeSettings = Path.Combine(_tempDir, "claude-settings.json");
        File.WriteAllText(claudeSettings, "{\"theme\":\"dark\",\"autoUpdatesChannel\":\"latest\"}");

        var codexHooks = Path.Combine(_tempDir, "codex-hooks.json");

        var installer = new AgentHookInstallerService();
        Assert.True(installer.InstallClaudeCodeHooks("C:\\ISLAND\\ISLAND-Bridge.exe", claudeSettings));
        Assert.True(installer.InstallCodexHooks("C:\\ISLAND\\ISLAND-Bridge.exe", codexHooks));

        var claudeJson = JsonDocument.Parse(File.ReadAllText(claudeSettings)).RootElement;
        Assert.Equal("dark", claudeJson.GetProperty("theme").GetString());
        Assert.True(claudeJson.GetProperty("hooks").TryGetProperty("PreToolUse", out _));

        Assert.Contains("ISLAND-Bridge", File.ReadAllText(codexHooks));

        Assert.True(installer.UninstallClaudeCodeHooks(claudeSettings));
        Assert.True(installer.UninstallCodexHooks(codexHooks));
        Assert.DoesNotContain("ISLAND-Bridge", File.ReadAllText(claudeSettings));
        Assert.DoesNotContain("ISLAND-Bridge", File.ReadAllText(codexHooks));
    }

    [Fact]
    public void MalformedPayload_DoesNotCrashAdapter()
    {
        var bad = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            PayloadJson = "{broken-json"
        }, _settings);

        Assert.Null(bad);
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
}
