using System.Windows;
using System.Windows.Threading;
using Island.App.Controls;
using Island.App.Views;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public sealed class FlapBoardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "island-done-" + Guid.NewGuid().ToString("N"));

    public FlapBoardTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Theory]
    [InlineData(AgentKind.ClaudeCode, "CLAUDE")]
    [InlineData(AgentKind.OpenAICodex, "CODEX")]
    [InlineData(AgentKind.Antigravity, "ANTIGRAVITY")]
    [InlineData(AgentKind.ChatGPT, "CHATGPT")]
    [InlineData(AgentKind.Custom, "AGENT")]
    [InlineData((AgentKind)99, "AGENT")]
    [InlineData(null, "AGENT")]
    public void EachAgentHasAShortName(AgentKind? agent, string expected)
        => Assert.Equal(expected, FlapBoardText.NameFor(agent));

    [Fact]
    public void LettersLockInFromLeftToRight()
    {
        WpfTestHost.Run(() =>
        {
            var board = new SplitFlapBoard();
            board.Show("CLAUDE", "DONE", SplitFlapBoard.Green, animate: true);
            double width = board.Width;
            Assert.True(board.IsFlipping);

            int locked = 0;
            for (double t = 0; t <= 1.2; t += 0.01)
            {
                // The front tiles stay put once they are right; later ones may match by chance
                string now = board.LettersAt(t);
                Assert.Equal("CLAUDEDONE"[..locked], now[..locked]);
                locked = Math.Max(locked, t < 0.4 ? 0 : (int)Math.Floor((t - 0.4) / 0.8 * 9 + 1e-6) + 1);
            }
            Assert.NotEqual("CLAUDEDONE", board.LettersAt(0));
            Assert.Equal("CLAUDEDONE", board.LettersAt(SplitFlapBoard.FlipSeconds));
            Assert.Equal(width, board.Width);
            board.Stop();

            board.Show("CODEX", "DONE", SplitFlapBoard.Green, animate: false);
            Assert.False(board.IsFlipping);
            Assert.Equal("CODEX DONE", board.Text);
        });
    }

    [Fact]
    public void WaitingWordsFlipAgainWhileTheNameStaysStill()
    {
        WpfTestHost.Run(() =>
        {
            var board = new SplitFlapBoard();
            board.Show("ANTIGRAVITY", FlapBoardText.NeedsYou, SplitFlapBoard.Orange, animate: false);
            double width = board.Width;
            Assert.Equal("ANTIGRAVITY NEEDS YOU", board.Text);
            Assert.InRange(width + 24, 300, 504); // inside the island's stage

            board.FlipWordAgain();
            Assert.Equal("ANTIGRAVITYNEEDSYOU", board.LettersAt(0));
            for (double t = 0; t <= 1.2; t += 0.05)
                Assert.StartsWith("ANTIGRAVITY", board.LettersAt(t));
            Assert.DoesNotContain("NEEDS", board.LettersAt(0.2));
            Assert.Equal("ANTIGRAVITYNEEDSYOU", board.LettersAt(1.2));
            Assert.Equal(width, board.Width);
            board.Stop();
        });
    }

    [Fact]
    public void TimerBoardBlinksTwiceAndNeverDisappears()
    {
        var levels = Enumerable.Range(0, 300).Select(i => SplitFlapBoard.BlinkOpacity(i * 0.01)).ToList();
        Assert.All(levels.Take(120), o => Assert.Equal(1, o));
        Assert.True(levels.Min() >= 0.35);
        int dips = 0;
        for (int i = 1; i < levels.Count; i++)
            if (levels[i - 1] >= 0.7 && levels[i] < 0.7) dips++;
        Assert.Equal(2, dips);
        Assert.Equal(1, levels[^1]);
    }

    private sealed class Rig(IslandWindow win, IslandStateMachine states, NotificationQueueService queue,
        LiveActivityService timer, AgentEventRouter router, AppSettings settings)
    {
        public IslandWindow Win => win;
        public IslandStateMachine States => states;
        public NotificationQueueService Queue => queue;
        public string Board => win.FlapBoard.Visibility == Visibility.Visible ? win.FlapBoard.Text : "(card)";

        public void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));

        public void Send(string source, string session, string hookEvent, string extra = "")
        {
            router.Ingest(new RawAgentBridgeEnvelope
            {
                Source = source, HookEvent = hookEvent, PayloadJson = $$"""{"session_id":"{{session}}"{{extra}}}"""
            }, settings);
            Pump();
        }

        public void FinishTimer()
        {
            timer.StartPreset(1);
            typeof(LiveActivityService).GetField("_runStartedUtc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(timer, DateTimeOffset.UtcNow.AddMinutes(-2));
            timer.Tick();
            Pump();
        }

        public void TimeUp() { queue.DismissCurrentAndAdvance(); Pump(); }

        public void Click()
        {
            win.NotificationPanel.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            Pump();
        }
    }

    private void WithIsland(Action<Rig> test) => WpfTestHost.Run(() =>
    {
        var settingsSvc = new SettingsService(Path.Combine(_dir, "settings.json"));
        var settings = settingsSvc.Current;
        settings.AnimationsEnabled = false;
        settings.NotificationsEnabled = true;
        settingsSvc.Update(settings);
        var history = new AgentHistoryService(Path.Combine(_dir, "history.json"));
        var router = new AgentEventRouter(history);
        using var engine = new UnifiedIntelligenceEngine(router, settings, Path.Combine(_dir, "memory.json"));
        var states = new IslandStateMachine();
        var queue = new NotificationQueueService();
        var timer = new LiveActivityService();
        var win = new IslandWindow(settingsSvc, new DisplayMonitorService(), new SmtcMediaService(),
            new CalendarService(Path.Combine(_dir, "cal.json")), new SystemMonitorService(), queue, timer,
            new FullscreenDetectorService(), router, history, states, suppressEnvironmentHooks: true, intelligenceEngine: engine);
        try { test(new Rig(win, states, queue, timer, router, settings)); }
        finally { win.Close(); }
    });

    [Fact]
    public void Done_ShowsOneBoardAfterAnother_AndErrorsKeepTheCard() => WithIsland(r =>
    {
        r.Send("claude", "a", "Stop");
        r.Send("antigravity", "b", "Stop");
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        Assert.Equal("CLAUDE DONE", r.Board);
        Assert.Equal(Visibility.Collapsed, r.Win.NotificationCard.Visibility);
        Assert.Equal(42, r.Win.CapsuleRoot.Height);
        double claude = r.Win.CapsuleRoot.Width;
        Assert.InRange(claude, 235, 265);

        r.TimeUp();
        Assert.Equal("ANTIGRAVITY DONE", r.Board);
        Assert.True(r.Win.CapsuleRoot.Width > claude);
        Assert.True(r.Win.FlapBoard.Width + 24 <= r.Win.CapsuleRoot.Width && r.Win.CapsuleRoot.Width <= r.Win.NotificationPanel.Width);

        r.Queue.Enqueue(new IslandNotification { Title = "Claude Code Encountered an Error", Kind = NotificationKind.AgentError });
        r.TimeUp();
        Assert.Equal("(card)", r.Board);
        Assert.Equal(Visibility.Visible, r.Win.NotificationCard.Visibility);
        Assert.Equal((416, 82, 416), (r.Win.CapsuleRoot.Width, r.Win.CapsuleRoot.Height, r.Win.NotificationPanel.Width));

        r.TimeUp();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    });

    [Theory]
    [InlineData("claude", "PermissionRequest", "CLAUDE NEEDS YOU")]
    [InlineData("codex", "PermissionRequest", "CODEX NEEDS YOU")]
    [InlineData("antigravity", "PermissionRequest", "ANTIGRAVITY NEEDS YOU")]
    [InlineData("chatgpt", "user-input-required", "CHATGPT NEEDS YOU")]
    [InlineData("something-new", "Event", "AGENT NEEDS YOU")]
    public void Waiting_StaysUntilTheAgentCarriesOn(string source, string hookEvent, string expected) => WithIsland(r =>
    {
        r.Send(source, "a", hookEvent, ",\"state\":\"WaitingForApproval\"");
        Assert.Equal(expected, r.Board);
        Assert.True(r.Queue.ActiveNotification!.StaysUntilHandled);
        Assert.True(r.Win.CapsuleRoot.Width <= r.Win.NotificationPanel.Width);

        r.Send(source, "a", source == "something-new" ? "Event" : "PreToolUse", ",\"tool_name\":\"Edit\",\"state\":\"Working\"");
        Assert.Null(r.Queue.ActiveNotification);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    });

    [Fact]
    public void Waiting_IsReplacedByDoneWhenTheAgentFinishes() => WithIsland(r =>
    {
        r.Send("claude", "a", "PermissionRequest");
        r.Send("claude", "a", "Stop");
        Assert.Equal("CLAUDE DONE", r.Board);
        r.TimeUp();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    });

    [Fact]
    public void Waiting_LetsOtherAlertsThroughAndComesBack() => WithIsland(r =>
    {
        r.Send("claude", "a", "PermissionRequest");
        r.Send("codex", "b", "PermissionRequest");
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);

        r.Queue.Enqueue(new IslandNotification { Title = "Low Battery", Kind = NotificationKind.Battery });
        r.Pump();
        Assert.Equal("(card)", r.Board);
        r.TimeUp();
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);

        // Opening another screen covers it, closing that brings it back
        r.States.TransitionTo(IslandState.Calendar);
        r.Pump();
        r.States.TransitionTo(IslandState.Compact);
        r.Pump();
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);

        r.Send("claude", "a", "PreToolUse", ",\"tool_name\":\"Edit\"");
        Assert.Equal("CODEX NEEDS YOU", r.Board);
    });

    [Fact]
    public void Waiting_RightClickDismissesUntilTheNextQuestion() => WithIsland(r =>
    {
        r.Send("claude", "a", "PermissionRequest");
        Assert.True(r.Win.DismissWaitingBoard());
        r.Pump();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);

        // Claude Code's own reminder about the same request
        r.Send("claude", "a", "Notification", ",\"notification_type\":\"permission_prompt\"");
        Assert.Null(r.Queue.ActiveNotification);

        r.Send("claude", "a", "PostToolUse", ",\"tool_name\":\"Edit\"");
        r.Send("claude", "a", "PermissionRequest");
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
    });

    [Fact]
    public void Waiting_ClickOpensTheAgentsPanel() => WithIsland(r =>
    {
        r.Send("claude", "a", "PermissionRequest");
        r.Click();
        Assert.Equal(IslandState.AgentActivity, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
        r.States.TransitionTo(IslandState.Compact);
        r.Pump();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    });

    [Fact]
    public void Timer_StaysUntilClicked_EvenWhenAnAgentNeedsYouToo() => WithIsland(r =>
    {
        r.FinishTimer();
        Assert.True(r.Queue.ActiveNotification!.StaysUntilHandled);
        r.Send("codex", "b", "PreToolUse", ",\"tool_name\":\"Edit\""); // an agent working does not clear it
        Assert.Equal("TIME'S UP", r.Board);

        // The newer one shows, and clicking it does not lose the timer
        r.Send("claude", "a", "PermissionRequest");
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        r.Click();
        Assert.Equal(IslandState.AgentActivity, r.States.CurrentState);
        r.States.TransitionTo(IslandState.Compact);
        r.Pump();
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        Assert.Equal("TIME'S UP", r.Board);

        r.Click();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
    });

    [Fact]
    public void Timer_TakesOverFromAWaitingAgent_WhichThenComesBack() => WithIsland(r =>
    {
        r.Send("claude", "a", "PermissionRequest");
        r.FinishTimer();
        Assert.Equal("TIME'S UP", r.Board);
        r.Click();
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
    });

    [Fact]
    public void BlinkingAgainKeepsTheLettersInPlace() => WpfTestHost.Run(() =>
    {
        var board = new SplitFlapBoard();
        board.Show(string.Empty, FlapBoardText.TimesUp, SplitFlapBoard.Orange, animate: false);
        board.BlinkAgain();
        Assert.True(board.IsFlipping);
        Assert.Equal("TIME'SUP", board.LettersAt(SplitFlapBoard.FlipSeconds));
        board.Stop();
    });

    [Fact]
    public void Timer_ShowsItsDismissButtonOnlyOnHover() => WithIsland(r =>
    {
        r.FinishTimer();
        Assert.Equal("TIME'S UP", r.Board);
        Assert.Equal(NotificationKind.TimerDone, r.Queue.ActiveNotification!.Kind);
        Assert.False(r.Win.DismissWaitingBoard()); // right-click still opens the menu here
        double width = r.Win.CapsuleRoot.Width;
        Assert.Equal(Visibility.Collapsed, r.Win.BoardDismissBtn.Visibility);

        r.Win.ShowBoardButton(true);
        Assert.Equal(Visibility.Visible, r.Win.BoardDismissBtn.Visibility);
        Assert.True(r.Win.CapsuleRoot.Width > width);
        r.Win.ShowBoardButton(false);
        Assert.Equal(width, r.Win.CapsuleRoot.Width);

        r.Click();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    });
}
