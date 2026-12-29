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

    private AgentSession Reply(string text, int second)
        => Send("Stop", second, $",\"last_assistant_message\":{System.Text.Json.JsonSerializer.Serialize(text)}");

    [Theory]
    [InlineData("All tests pass.\n\nDo you want me to commit these six files and push them to `main`?")]
    [InlineData("Two choices.\n\n1. Commit?\n2. Upload the zip? That would make it public.")]
    [InlineData("**Shall I go ahead?**")]
    [InlineData("Shall I run this?\n\n```\ngit push\n```")]
    public void ReplyEndingWithAQuestion_NeedsYourAnswer(string reply)
    {
        Send("UserPromptSubmit", 0);
        var session = Reply(reply, 5);

        Assert.Equal(AgentActivityState.WaitingForUserInput, session.State);
        Assert.Contains("Needs Input", Assert.Single(_popUps).Title);
        Assert.DoesNotContain(session.RecentEvents, e => e.TaskSummary.Contains("Shall") || e.TaskSummary.Contains("commit"));

        // The reminder a minute later neither clears it nor pops up again
        Assert.Equal(AgentActivityState.WaitingForUserInput, Notify("idle_prompt", 65).State);
        Assert.Single(_popUps);

        // Typing the answer starts a new turn
        int turn = session.TurnIndex;
        session = Send("UserPromptSubmit", 90);
        Assert.Equal(AgentActivityState.Working, session.State);
        Assert.Equal(turn + 1, session.TurnIndex);
        Assert.True(session.TaskStartedUtc > _t0);
    }

    [Theory]
    [InlineData("Is it safe? Yes.\n\nIt is up and checked.")]
    [InlineData("See https://example.com/search?q=1 for more.")]
    [InlineData("Done.\n\n```\nvar x = a ? b : c;\n```")]
    [InlineData("You could send this:\n\n> Want the new beta?")]
    [InlineData("")]
    public void ReplyWithoutAClosingQuestion_IsDone(string reply)
    {
        Send("UserPromptSubmit", 0);
        Assert.Equal(AgentActivityState.Completed, Reply(reply, 5).State);
    }

    [Fact]
    public void MultipleChoiceQuestion_NeedsYourAnswerUntilAnswered()
    {
        Send("UserPromptSubmit", 0);
        const string tool = ",\"tool_name\":\"AskUserQuestion\"";
        Assert.Equal(AgentActivityState.WaitingForUserInput, Send("PreToolUse", 2, tool).State);
        Assert.Equal(AgentActivityState.WaitingForUserInput, Send("PermissionRequest", 3, tool).State);
        Assert.Equal(AgentActivityState.WaitingForUserInput, Notify("permission_prompt", 9).State);
        Assert.Equal(AgentActivityState.Working, Send("PostToolUse", 20, tool).State);
    }
}
