using Island.Core.Intelligence;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

/// <summary>Claude Code sends idle_prompt about a minute after it finishes. That is not a question.</summary>
public sealed class ClaudeIdleNotificationTests : IDisposable
{
    private readonly string _historyPath = Path.Combine(Path.GetTempPath(), $"island_idle_{Guid.NewGuid():N}.json");
    private readonly AgentEventRouter _router;
    private readonly AppSettings _settings = new();
    private readonly DateTimeOffset _t0 = DateTimeOffset.UtcNow.AddMinutes(-2);
    private readonly List<AgentNotification> _popUps = new();

    public ClaudeIdleNotificationTests()
    {
        _router = new AgentEventRouter(new AgentHistoryService(_historyPath));
        _router.NotificationReady += (_, n) => _popUps.Add(n);
    }

    public void Dispose()
    {
        try { File.Delete(_historyPath); } catch { }
    }

    private AgentSession Send(string hookEvent, int second, string extra = "")
    {
        _router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = hookEvent,
            ReceivedUtc = _t0.AddSeconds(second),
            PayloadJson = $$"""{"session_id":"cl-idle","cwd":"C:\\Repos\\ISLAND"{{extra}}}"""
        }, _settings);
        return _router.GetSession("ClaudeCode:cl-idle")!;
    }

    private AgentSession Notify(string type, int second)
        => Send("Notification", second, $",\"notification_type\":\"{type}\",\"message\":\"Claude is waiting for your input\"");

    private void FinishATask()
    {
        Send("UserPromptSubmit", 0);
        Send("PreToolUse", 2, ",\"tool_name\":\"Read\"");
        Assert.Equal(AgentActivityState.Completed, Send("Stop", 5).State);
        _popUps.Clear();
    }

    [Fact]
    public void IdleNotification_LeavesAFinishedSessionDone()
    {
        FinishATask();
        var before = _router.GetSession("ClaudeCode:cl-idle")!;
        var (updated, events) = (before.UpdatedUtc, before.EventCount);

        var session = Notify("idle_prompt", 65);

        Assert.Equal(AgentActivityState.Completed, session.State);
        Assert.False(session.IsWaiting);
        Assert.Equal(updated, session.UpdatedUtc);
        Assert.Equal(events, session.EventCount);
        Assert.Empty(_popUps);
        Assert.Equal("Completed", Assert.Single(_router.GetAttentionQueue()).Category);

        Assert.Equal(AgentActivityState.Working, Send("UserPromptSubmit", 70).State);
    }

    [Theory]
    [InlineData("permission_prompt", AgentActivityState.WaitingForApproval)]
    [InlineData("elicitation_dialog", AgentActivityState.WaitingForUserInput)]
    public void RealRequests_StillNeedYouAfterAFinishedTask(string type, AgentActivityState expected)
    {
        FinishATask();
        Assert.Equal(expected, Notify(type, 65).State);
    }

    [Fact]
    public void IdleNotification_KeepsAnUnansweredPermissionRequestWaiting()
    {
        Send("UserPromptSubmit", 0);
        Send("PermissionRequest", 2, ",\"tool_name\":\"Bash\"");
        Assert.True(Notify("idle_prompt", 62).IsWaiting);
    }
}
