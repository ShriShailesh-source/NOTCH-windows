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

public sealed class DoneBoardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "island-done-" + Guid.NewGuid().ToString("N"));

    public DoneBoardTests() => Directory.CreateDirectory(_dir);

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
        => Assert.Equal(expected, DoneBoardText.NameFor(agent));

    [Fact]
    public void LettersLockInFromLeftToRight()
    {
        WpfTestHost.Run(() =>
        {
            var board = new SplitFlapBoard();
            board.Show("CLAUDE", "DONE", animate: true);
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

            board.Show("CODEX", "DONE", animate: false);
            Assert.False(board.IsFlipping);
            Assert.Equal("CODEX DONE", board.Text);
        });
    }

    [Fact]
    public void Island_ShowsTheBoardForDone_AndTheCardForEverythingElse()
    {
        WpfTestHost.Run(() =>
        {
            var settingsSvc = new SettingsService(Path.Combine(_dir, "settings.json"));
            var settings = settingsSvc.Current;
            settings.AnimationsEnabled = false;
            settings.NotificationsEnabled = true;
            settingsSvc.Update(settings);
            var history = new AgentHistoryService(Path.Combine(_dir, "history.json"));
            var router = new AgentEventRouter(history);
            using var engine = new Island.Core.Intelligence.UnifiedIntelligenceEngine(router, settings, Path.Combine(_dir, "memory.json"));
            var states = new IslandStateMachine();
            var queue = new NotificationQueueService();
            var win = new IslandWindow(settingsSvc, new DisplayMonitorService(), new SmtcMediaService(),
                new CalendarService(Path.Combine(_dir, "cal.json")), new SystemMonitorService(), queue, new LiveActivityService(),
                new FullscreenDetectorService(), router, history, states, suppressEnvironmentHooks: true, intelligenceEngine: engine);
            try
            {
                void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Background, new Action(() => { }));
                void Stop(string source, string session) => router.Ingest(new RawAgentBridgeEnvelope
                {
                    Source = source, HookEvent = "Stop", PayloadJson = $$"""{"session_id":"{{session}}"}"""
                }, settings);

                // Two agents finish together: one board, then the other
                Stop("claude", "a");
                Stop("antigravity", "b");
                Pump();
                Assert.Equal(IslandState.Notification, states.CurrentState);
                Assert.Equal("CLAUDE DONE", win.DoneBoard.Text);
                Assert.Equal(Visibility.Visible, win.DoneBoard.Visibility);
                Assert.Equal(Visibility.Collapsed, win.NotificationCard.Visibility);
                Assert.Equal(42, win.CapsuleRoot.Height);
                double claude = win.CapsuleRoot.Width;
                Assert.InRange(claude, 235, 265);

                queue.DismissCurrentAndAdvance();
                Pump();
                Assert.Equal("ANTIGRAVITY DONE", win.DoneBoard.Text);
                Assert.True(win.CapsuleRoot.Width > claude);
                Assert.True(win.DoneBoard.Width + 24 <= win.CapsuleRoot.Width && win.CapsuleRoot.Width <= win.NotificationPanel.Width);

                // A question still gets the full card
                queue.Enqueue(new IslandNotification { Title = "Claude Code Needs Input", Kind = NotificationKind.AgentWaiting, Agent = AgentKind.ClaudeCode });
                queue.DismissCurrentAndAdvance();
                Pump();
                Assert.Equal(Visibility.Visible, win.NotificationCard.Visibility);
                Assert.Equal(Visibility.Collapsed, win.DoneBoard.Visibility);
                Assert.Equal(416, win.CapsuleRoot.Width);
                Assert.Equal(82, win.CapsuleRoot.Height);

                queue.DismissCurrentAndAdvance();
                Pump();
                Assert.Equal(IslandState.Compact, states.CurrentState);
            }
            finally { win.Close(); }
        });
    }
}
