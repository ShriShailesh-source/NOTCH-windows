using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Island.App.Services;
using Island.App.Views;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.State;
using Xunit;
using Candidate = Island.App.Services.AgentWindow.Candidate;

namespace Island.Tests;

/// <summary>Allow and Deny, the quiet dot, and the summary after being away.</summary>
public sealed class AgentAnswerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-answer").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private static RawAgentBridgeEnvelope Request(string tool, object input, string session = "a", string agent = "", string source = "claude") => new()
    {
        Source = source, HookEvent = "PermissionRequest", HostProcesses = [101],
        PayloadJson = JsonSerializer.Serialize(new { session_id = session, cwd = @"C:\work\website", agent_id = agent, tool_name = tool, tool_input = input })
    };

    private static AgentQuestion Ask(IslandRig r, string command, string session = "a", string agent = "")
    {
        var e = Request("Bash", new { command }, session, agent);
        e = e with { Question = AgentQuestion.From(e) };
        r.Router.Ingest(e, r.Settings);
        r.Pump();
        return e.Question!;
    }

    private static void Press(IslandRig r, Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        r.WaitFor(() => r.Queue.ActiveNotification is null);
        r.Pump();
    }

    [Fact]
    public void OnlyWhatCanBeShownInFull_CanBeAnswered()
    {
        Assert.Equal("npm install\nnpm test", AgentQuestion.From(Request("Bash", new { command = "npm install\r\nnpm test", description = "x", timeout = 5 }))!.Detail);
        Assert.Equal(@"C:\work\a.txt", AgentQuestion.From(Request("Edit", new { file_path = @"C:\work\a.txt", old_string = "a", new_string = "b" }))!.Detail);
        Assert.Null(AgentQuestion.From(Request("Bash", new { command = "ls", dangerouslyDisableSandbox = true })));
        Assert.Null(AgentQuestion.From(Request("Bash", new { command = "ls", something_new = 1 })));
        Assert.Null(AgentQuestion.From(Request("Bash", new { command = "echo \u202Eexe.txt" })));
        Assert.Null(AgentQuestion.From(Request("Bash", new { command = "echo a\u200Bb" })));
        Assert.Null(AgentQuestion.From(Request("Bash", new { command = "echo ok\rrm x" })));
        Assert.Null(AgentQuestion.From(Request("Bash", new { command = "  " })));
        Assert.Null(AgentQuestion.From(Request("AskUserQuestion", new { questions = new[] { "?" } })));
        Assert.Null(AgentQuestion.From(Request("ExitPlanMode", new { plan = "x" })));
        Assert.Null(AgentQuestion.From(Request("mcp__mail__send", new { to = "x" })));
        Assert.Null(AgentQuestion.From(Request("Bash", new { command = "ls" }, source: "codex")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheButtonsAnswer_AndTheBoardLeaves(bool allow) => IslandRig.Run(_dir, r =>
    {
        r.Win.AskSettles = TimeSpan.Zero;
        var q = Ask(r, "npm install");
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        Assert.Equal(Visibility.Visible, r.Win.AskButtons.Visibility);
        Assert.Equal("npm install", r.Win.AskText.Text);
        Press(r, allow ? r.Win.AskAllowBtn : r.Win.AskDenyBtn);
        Assert.Equal(allow, q.Answer.Result);
        Assert.Null(r.Queue.ActiveNotification);
        Assert.NotEqual(AgentActivityState.WaitingForApproval, r.Router.GetSessionsSnapshot().Single().State);
    });

    [Fact]
    public void AClickRightAsItAppears_DoesNotCount() => IslandRig.Run(_dir, r =>
    {
        r.Win.AskSettles = TimeSpan.FromMinutes(1);
        var q = Ask(r, "npm install");
        r.Win.AskAllowBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(q.IsOpen);
    });

    [Fact]
    public void ALongCommand_CannotBeAllowedFromHere() => IslandRig.Run(_dir, r =>
    {
        Ask(r, string.Join("\n", Enumerable.Repeat("echo one more line", 20)));
        Assert.Equal(Visibility.Visible, r.Win.AskPanel.Visibility);
        Assert.Equal(Visibility.Collapsed, r.Win.AskButtons.Visibility);
    });

    [Fact]
    public void AnsweredInTheTerminal_TheQuestionGoes() => IslandRig.Run(_dir, r =>
    {
        var q = Ask(r, "npm install");
        r.Send("claude", "a", "Notification", ",\"notification_type\":\"permission_prompt\"");
        Assert.True(q.IsOpen);
        r.Send("claude", "a", "PostToolUse", ",\"tool_name\":\"Bash\"");
        Assert.Null(q.Answer.Result);
        Assert.Null(r.Queue.ActiveNotification);
    });

    [Fact]
    public void TwoHelpersAsking_AreAnsweredOneByOne() => IslandRig.Run(_dir, r =>
    {
        r.Win.AskSettles = TimeSpan.Zero;
        var one = Ask(r, "one", agent: "x");
        var two = Ask(r, "two", agent: "y");
        r.WaitFor(() => r.Win.AskText.Text == "two");
        r.Win.AskAllowBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        r.WaitFor(() => r.Win.AskText.Text == "one");
        Assert.True(two.Answer.Result);
        Assert.True(one.IsOpen);
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        Press(r, r.Win.AskDenyBtn);
        Assert.False(one.Answer.Result);
    });

    [Fact]
    public void PuttingItAway_LeavesTheQuestionToTheTerminal_AndTheNextOneShows() => IslandRig.Run(_dir, r =>
    {
        var first = Ask(r, "one");
        Assert.True(r.Win.DismissWaitingBoard());
        Assert.True(first.IsOpen);
        Assert.Null(r.Queue.ActiveNotification);
        Ask(r, "two");
        Assert.Equal("two", r.Win.AskText.Text);
        Assert.NotNull(r.Queue.ActiveNotification);
        Assert.False(first.IsOpen);
    });

    [Fact]
    public void WithoutAQuestion_TheBoardIsAsBefore() => IslandRig.Run(_dir, r =>
    {
        r.Send("claude", "a", "PermissionRequest");
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        Assert.Equal(Visibility.Collapsed, r.Win.AskPanel.Visibility);
    });

    [Fact]
    public void AlreadyInThatTerminal_OnlyADot_UntilItIsLeft() => IslandRig.Run(_dir, r =>
    {
        bool there = true;
        r.Win.IsAgentInFront = _ => Task.FromResult(there);
        Ask(r, "npm install");
        Assert.Null(r.Queue.ActiveNotification);
        r.Win.EndAgentPillTimeForTest();
        Assert.Equal(Visibility.Visible, r.Win.QuietDot.Visibility);

        there = false;
        r.Win.LookAgainAsync().GetAwaiter().GetResult();
        r.Pump();
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        Assert.Equal(Visibility.Collapsed, r.Win.QuietDot.Visibility);

        there = true;
        r.Win.LookAgainAsync().GetAwaiter().GetResult();
        r.Pump();
        r.Win.EndAgentPillTimeForTest();
        Assert.Null(r.Queue.ActiveNotification);
        Assert.Equal(Visibility.Visible, r.Win.QuietDot.Visibility);

        r.Send("claude", "a", "PostToolUse", ",\"tool_name\":\"Bash\"");
        Assert.False(r.Win.IsQuietlyWaiting);
        Assert.Equal(Visibility.Collapsed, r.Win.QuietDot.Visibility);
    });

    [Fact]
    public void OnlyTheTabThatShows_CountsAsInFront()
    {
        static Candidate Tab(int pid, int window) => new(pid, pid, "PseudoConsoleWindow", "", window, "CASCADIA_HOSTING_WINDOW_CLASS", true);
        Candidate[] windows = [Tab(101, 301), Tab(102, 301), Tab(103, 302), new(400, 400, "Chrome_WidgetWin_1", "website", 400, "Chrome_WidgetWin_1", true)];
        var two = AgentWindow.TabsIn(windows, 301, [201, 101, 10], 10, 20)!.Value;
        Assert.Equal(101, two.Own);
        Assert.Equal([102], two.Others);
        Assert.Empty(AgentWindow.TabsIn(windows, 302, [103, 10], 10, 20)!.Value.Others);
        Assert.Null(AgentWindow.TabsIn(windows, 302, [101, 10], 10, 20));
        Assert.Null(AgentWindow.TabsIn(windows, 400, [400, 10], 10, 20)); // an editor may be showing something else
        Assert.Equal("Fix login", AgentWindow.Plain("✳ Fix login "));
    }

    [Fact]
    public void BackAfterAWhile_OneSummary() => IslandRig.Run(_dir, r =>
    {
        var idle = TimeSpan.FromMinutes(1);
        r.Win.IdleFor = () => idle;
        foreach (string s in new[] { "a", "b" })
        {
            r.Send("claude", s, "UserPromptSubmit");
            r.Send("claude", s, "Stop");
        }
        r.Send("codex", "c", "PermissionRequest");
        idle = TimeSpan.FromMinutes(9);
        r.Win.CheckIfBack();
        idle = TimeSpan.Zero;
        r.Win.CheckIfBack();
        r.Pump();
        Assert.Equal(NotificationKind.WhileAway, r.Queue.ActiveNotification!.Kind);
        Assert.Equal("Claude finished 2 tasks · Codex is waiting", r.Queue.ActiveNotification.Subtitle);
        r.TimeUp();
        Assert.Equal("CODEX NEEDS YOU", r.Board);
        r.Win.CheckIfBack();
        Assert.Equal(NotificationKind.AgentWaiting, r.Queue.ActiveNotification!.Kind);
    });

    [Fact]
    public void AShortPause_IsNotBeingAway() => IslandRig.Run(_dir, r =>
    {
        var idle = TimeSpan.FromMinutes(1);
        r.Win.IdleFor = () => idle;
        r.Send("claude", "a", "UserPromptSubmit");
        r.Send("claude", "a", "Stop");
        r.Win.CheckIfBack();
        idle = TimeSpan.Zero;
        r.Win.CheckIfBack();
        Assert.DoesNotContain(r.Queue.Snapshot(), n => n.Kind == NotificationKind.WhileAway);
    });

    [Fact]
    public void ALockedPc_CountsAsAway_UntilItIsUnlocked() => IslandRig.Run(_dir, r =>
    {
        r.Win.IdleFor = () => TimeSpan.Zero;
        r.Win.SetLocked(true);
        r.Send("claude", "a", "UserPromptSubmit");
        r.Send("claude", "a", "Stop");
        r.Win.CheckIfBack();
        Assert.DoesNotContain(r.Queue.Snapshot(), n => n.Kind == NotificationKind.WhileAway);
        r.Win.SetLocked(false);
        r.Win.CheckIfBack();
        Assert.Equal("Claude finished a task", r.Queue.Snapshot().Single(n => n.Kind == NotificationKind.WhileAway).Subtitle);
    });

    [Theory]
    [InlineData(true, "a")]
    [InlineData(false, "d")]
    [InlineData(null, "")]
    public async Task TheAnswerGoesBackThroughThePipe(bool? answer, string expected)
    {
        string name = Guid.NewGuid().ToString("N");
        using var server = new NamedPipeAgentBridgeServer(name);
        AgentQuestion? asked = null;
        server.EnvelopeReceived += (_, e) =>
        {
            asked = e.Question;
            if (answer is { } allow) e.Question!.Reply(allow); else e.Question!.Withdraw();
        };
        server.Start();
        using var pipe = new NamedPipeClientStream(".", NamedPipeAgentBridgeServer.QuestionPipeName + name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Request("Bash", new { command = "ls\nls" })) + "\n"));
        var got = new byte[1];
        int n = await pipe.ReadAsync(got).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(expected, Encoding.UTF8.GetString(got, 0, n));
        Assert.NotNull(asked);
    }

    [Fact]
    public async Task TheAgentLeaving_ClosesItsQuestion()
    {
        string name = Guid.NewGuid().ToString("N");
        using var server = new NamedPipeAgentBridgeServer(name);
        var came = new TaskCompletionSource<AgentQuestion>();
        server.EnvelopeReceived += (_, e) => came.SetResult(e.Question!);
        server.Start();
        using (var pipe = new NamedPipeClientStream(".", NamedPipeAgentBridgeServer.QuestionPipeName + name, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await pipe.ConnectAsync(5000);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(Request("Bash", new { command = "ls" })) + "\n"));
            Assert.True((await came.Task.WaitAsync(TimeSpan.FromSeconds(10))).IsOpen);
        }
        Assert.Null(await came.Task.Result.Answer.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void AnOldConnection_IsRenewedSoThatClaudeCanWait()
    {
        string path = Path.Combine(_dir, "claude.json");
        var hooks = new AgentHookInstallerService();
        Assert.True(hooks.InstallClaudeCodeHooks(@"C:\ISLAND\ISLAND-Bridge.exe", path));
        Assert.True(hooks.ValidateHookConfig(AgentKind.ClaudeCode, path).Valid);
        string text = File.ReadAllText(path);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "3600"));
        File.WriteAllText(path, text.Replace("3600", "5"));
        Assert.False(hooks.ValidateHookConfig(AgentKind.ClaudeCode, path).Valid);
    }
}
