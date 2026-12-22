using System.Text.Json;
using Island.Core.Intelligence;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

public sealed class UniversalAgentTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AgentHistoryService _history;
    private readonly AgentEventRouter _router;
    private readonly AppSettings _settings;

    public UniversalAgentTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"IslandUniversalAgentTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _history = new AgentHistoryService(Path.Combine(_tempDir, "agent-history.json"));
        _router = new AgentEventRouter(_history);
        _settings = AppSettings.Default;
        _settings.AgentNotifyOnFileEdit = true;
    }

    [Fact]
    public void AntigravityAdapter_NormalizesLifecycleToolsCancellationAndPrivacy()
    {
        var start = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "SessionStart",
            IsSimulated = true,
            PayloadJson = "{\"conversationId\":\"agy-1\",\"workspacePaths\":[\"C:\\\\Work\\\\DataForge\"],\"modelName\":\"Gemini 2.5 Pro\"}"
        }, _settings);

        Assert.NotNull(start);
        Assert.Equal(AgentKind.Antigravity, start!.Agent);
        Assert.Equal("DataForge", start.ProjectName);
        Assert.Equal("Gemini 2.5 Pro", start.ModelName);
        Assert.Equal(AgentActivityState.Initialising, start.State);

        var edit = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(1),
            PayloadJson = "{\"conversationId\":\"agy-1\",\"cwd\":\"C:\\\\Work\\\\DataForge\",\"toolCall\":{\"name\":\"replace_file_content\",\"args\":{\"TargetFile\":\"src\\\\Solver.cs\",\"Instruction\":\"Bearer sk-secret12345\"}}}"
        }, _settings);

        Assert.Equal(AgentActivityState.EditingFiles, edit!.State);
        Assert.Equal("src\\Solver.cs", edit.FilePath);

        var testRun = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PostToolUse",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(2),
            PayloadJson = "{\"conversationId\":\"agy-1\",\"cwd\":\"C:\\\\Work\\\\DataForge\",\"toolCall\":{\"name\":\"run_command\",\"args\":{\"CommandLine\":\"dotnet test DataForge.sln --token sk-leak999\"}}}"
        }, _settings);

        Assert.Equal(AgentActivityState.RunningTests, testRun!.State);
        Assert.Equal("Passed", testRun.TestOutcome);
        Assert.DoesNotContain("sk-leak999", testRun.CommandLine);

        var cancelled = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "Stop",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(3),
            PayloadJson = "{\"conversationId\":\"agy-1\",\"cwd\":\"C:\\\\Work\\\\DataForge\",\"terminationReason\":\"USER_CANCELED\"}"
        }, _settings);

        Assert.Equal(AgentActivityState.Cancelled, cancelled!.State);
        var session = _router.GetSession("Antigravity:agy-1")!;
        Assert.Single(session.ChangedFiles);
        Assert.False(session.IsActive);
    }

    [Fact]
    public void ChatGPTAdapter_DeduplicatesSessionsLinkedToCodex_AndHandlesStandalone()
    {
        _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "codex",
            HookEvent = "SessionStart",
            IsSimulated = true,
            PayloadJson = "{\"session_id\":\"codex-thread-99\",\"cwd\":\"C:\\\\Projects\\\\ApiServer\"}"
        }, _settings);

        var dupChatGpt = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "chatgpt",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(1),
            PayloadJson = "{\"session_id\":\"cgpt-linked\",\"codex_session_id\":\"codex-thread-99\",\"cwd\":\"C:\\\\Projects\\\\ApiServer\",\"tool_name\":\"Edit\",\"file_path\":\"Program.cs\"}"
        }, _settings);

        Assert.Null(dupChatGpt);
        Assert.Single(_router.GetSessionsSnapshot());

        var standaloneChatGpt = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "chatgpt",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            ReceivedUtc = DateTimeOffset.UtcNow.AddSeconds(2),
            PayloadJson = "{\"session_id\":\"cgpt-standalone\",\"cwd\":\"C:\\\\Projects\\\\WebUI\",\"tool_name\":\"Edit\",\"file_path\":\"App.tsx\"}"
        }, _settings);

        Assert.NotNull(standaloneChatGpt);
        Assert.Equal(AgentKind.ChatGPT, standaloneChatGpt!.Agent);
        Assert.Equal(2, _router.GetSessionsSnapshot().Count);
    }

    [Fact]
    public void SimultaneousFourSessions_TwoCodexOneClaudeOneAntigravity_AppearIndependently()
    {
        var t0 = DateTimeOffset.UtcNow;
        _router.Ingest(new RawAgentBridgeEnvelope { Source = "codex", HookEvent = "PreToolUse", IsSimulated = true, ReceivedUtc = t0, PayloadJson = "{\"session_id\":\"c-a\",\"cwd\":\"C:\\\\Repo\\\\Alpha\",\"tool_name\":\"Edit\",\"file_path\":\"A.cs\"}" }, _settings);
        _router.Ingest(new RawAgentBridgeEnvelope { Source = "codex", HookEvent = "PreToolUse", IsSimulated = true, ReceivedUtc = t0.AddSeconds(1), PayloadJson = "{\"session_id\":\"c-b\",\"cwd\":\"C:\\\\Repo\\\\Beta\",\"tool_name\":\"Bash\",\"command\":\"dotnet build\"}" }, _settings);
        _router.Ingest(new RawAgentBridgeEnvelope { Source = "claude", HookEvent = "PreToolUse", IsSimulated = true, ReceivedUtc = t0.AddSeconds(2), PayloadJson = "{\"session_id\":\"cl-1\",\"cwd\":\"C:\\\\Repo\\\\Gamma\",\"tool_name\":\"Read\",\"file_path\":\"README.md\"}" }, _settings);
        _router.Ingest(new RawAgentBridgeEnvelope { Source = "antigravity", HookEvent = "PreToolUse", IsSimulated = true, ReceivedUtc = t0.AddSeconds(3), PayloadJson = "{\"conversationId\":\"ag-1\",\"cwd\":\"C:\\\\Repo\\\\Delta\",\"toolCall\":{\"name\":\"write_to_file\",\"args\":{\"TargetFile\":\"New.cs\"}}}" }, _settings);

        var sessions = _router.GetSessionsSnapshot();
        Assert.Equal(4, sessions.Count);
        Assert.Equal(2, sessions.Count(s => s.Agent == AgentKind.OpenAICodex));
        Assert.Single(sessions, s => s.Agent == AgentKind.ClaudeCode);
        Assert.Single(sessions, s => s.Agent == AgentKind.Antigravity);

        var timelineAll = _router.GetTimelineSnapshot();
        Assert.Equal(4, timelineAll.Count);
        Assert.Equal("ag-1", timelineAll[0].SessionId); // newest first
        Assert.Single(_router.GetTimelineSnapshot(AgentKind.OpenAICodex, "Beta"));
    }

    [Fact]
    public void DiagnosticPing_VerifiesProviderWithoutCreatingFakeSessionsOrHistory()
    {
        (AgentKind Provider, DateTimeOffset Ts)? verified = null;
        _router.ProviderVerified += (_, v) => verified = v;

        var ev = _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "__diagnostic_ping",
            IsDiagnosticPing = true,
            IsSimulated = false,
            PayloadJson = "{}"
        }, _settings);

        Assert.Null(ev);
        Assert.NotNull(verified);
        Assert.Equal(AgentKind.Antigravity, verified!.Value.Provider);
        Assert.Empty(_router.GetSessionsSnapshot());
        Assert.Empty(_history.Query());
    }

    [Fact]
    public void HookInstaller_PreservesUserHooksInAntigravity_AndRequiresVerificationBeforeConnected()
    {
        string claudePath = Path.Combine(_tempDir, "claude.json");
        string codexPath = Path.Combine(_tempDir, "codex.json");
        string agyPath = Path.Combine(_tempDir, "agy-hooks.json");
        string diagPath = Path.Combine(_tempDir, "diag.json");

        File.WriteAllText(agyPath, "{\"user-lint\":{\"PostToolUse\":[{\"matcher\":\"*\",\"hooks\":[{\"command\":\"echo ok\"}]}]}}");

        var installer = new AgentHookInstallerService(diagPath);
        Assert.True(installer.InstallAntigravityHooks("C:\\ISLAND\\ISLAND-Bridge.exe", agyPath));

        var agyRoot = JsonDocument.Parse(File.ReadAllText(agyPath)).RootElement;
        Assert.True(agyRoot.TryGetProperty("user-lint", out _));
        Assert.True(agyRoot.TryGetProperty("island-activity-observer", out _));

        // Before live event or ping, ConnectionVerified must remain false
        var unverified = installer.InspectStatus(null, claudePath, codexPath, agyPath);
        var agyStatusBefore = Assert.Single(unverified, s => s.Agent == AgentKind.Antigravity);
        Assert.True(agyStatusBefore.HooksConnected);
        Assert.False(agyStatusBefore.ConnectionVerified);

        // Record genuine verified timestamp -> now ConnectionVerified becomes true
        installer.RecordVerifiedConnection(AgentKind.Antigravity, DateTimeOffset.UtcNow);
        var verifiedList = installer.InspectStatus(null, claudePath, codexPath, agyPath);
        var agyStatusAfter = Assert.Single(verifiedList, s => s.Agent == AgentKind.Antigravity);
        Assert.True(agyStatusAfter.ConnectionVerified);

        // ChatGPT stays unverified & unavailable when no standalone bridge event arrived
        var cgptStatus = Assert.Single(verifiedList, s => s.Agent == AgentKind.ChatGPT);
        Assert.False(cgptStatus.ConnectionVerified);

        // Clean uninstall preserves user-lint
        Assert.True(installer.UninstallAntigravityHooks(agyPath));
        var agyAfterRemove = JsonDocument.Parse(File.ReadAllText(agyPath)).RootElement;
        Assert.True(agyAfterRemove.TryGetProperty("user-lint", out _));
        Assert.False(agyAfterRemove.TryGetProperty("island-activity-observer", out _));
    }

    [Fact]
    public void ProviderToggles_FilterEventsAndNotifications_AndTimelinePersistsAcrossRestart()
    {
        var histPath = Path.Combine(_tempDir, "persist-hist.json");
        var h1 = new AgentHistoryService(histPath);
        var r1 = new AgentEventRouter(h1);

        var customSettings = _settings.Clone();
        customSettings.AgentEnableClaudeCode = false;
        customSettings.AgentNotifyAntigravity = false;

        var blockedClaude = r1.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            IsSimulated = true,
            PayloadJson = "{\"session_id\":\"cl-off\",\"cwd\":\"C:\\\\Repo\\\\X\",\"tool_name\":\"Edit\"}"
        }, customSettings);
        Assert.Null(blockedClaude);

        var notifications = new List<AgentNotification>();
        r1.NotificationReady += (_, n) => notifications.Add(n);

        var agyAllowed = r1.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "antigravity",
            HookEvent = "PermissionRequest",
            IsSimulated = true,
            PayloadJson = "{\"conversationId\":\"ag-on\",\"cwd\":\"C:\\\\Repo\\\\LiveProj\"}"
        }, customSettings);
        Assert.NotNull(agyAllowed);
        Assert.Empty(notifications); // Notification suppressed per provider setting!

        // Reload on fresh instance after restart
        var h2 = new AgentHistoryService(histPath);
        var timeline = h2.QueryTimeline();
        Assert.Single(timeline);
        Assert.Equal(AgentKind.Antigravity, timeline[0].Agent);
        Assert.Equal("LiveProj", timeline[0].ProjectName);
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
