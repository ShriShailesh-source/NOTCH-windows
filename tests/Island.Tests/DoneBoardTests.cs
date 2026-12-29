using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Island.App.Controls;
using Island.Core.Models;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

/// <summary>With the pet off, the Done board drops in, turns green and waits to be noticed.</summary>
public sealed class DoneBoardTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-doneboard").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private void WithIsland(Action<IslandRig> test, bool animate = false)
        => IslandRig.Run(_dir, test, s => { s.AnimationsEnabled = animate; s.PetEnabled = false; });

    private static void Finish(IslandRig r)
    {
        r.Send("claude", "a", "UserPromptSubmit");
        r.Send("claude", "a", "Stop");
        Assert.Equal("CLAUDE DONE", r.Board);
    }

    private static void MoveOnto(IslandRig r) => r.Win.PointerEnteredDone(r.Win.DoneCursor.X + 40, r.Win.DoneCursor.Y);
    private static double Left(IslandRig r) => r.Win.DoneTimeLeft!.Value.TotalSeconds;

    [Fact]
    public void Ignored_ItStaysForAMinute() => WithIsland(r =>
    {
        Finish(r);
        Assert.InRange(Left(r), 58, 60);
    });

    [Fact]
    public void Ignored_ItThenClosesByItself() => WithIsland(r =>
    {
        r.Win.DoneStays = TimeSpan.FromSeconds(1);
        Finish(r);
        r.WaitFor(() => r.States.CurrentState == IslandState.Compact);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
    });

    [Fact]
    public void PointingAtIt_ClosesItASecondLater() => WithIsland(r =>
    {
        Finish(r);
        r.Wait(700);
        MoveOnto(r);
        Assert.InRange(Left(r), 0.8, 1);
        r.Wait(300);
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        MoveOnto(r); // going off and on again does not start the second over
        Assert.InRange(Left(r), 0, 1);
        r.WaitFor(() => r.States.CurrentState == IslandState.Compact);
        Assert.Null(r.Queue.ActiveNotification);
    });

    [Fact]
    public void APointerAlreadyThere_DoesNotCount() => WithIsland(r =>
    {
        Finish(r);
        MoveOnto(r); // the board came down onto a pointer that happened to be moving there
        Assert.True(Left(r) > 50);
        r.Wait(700);
        r.Win.PointerEnteredDone(r.Win.DoneCursor.X, r.Win.DoneCursor.Y); // it has not moved since
        Assert.True(Left(r) > 50);
        MoveOnto(r);
        Assert.True(Left(r) <= 1);
    });

    [Fact]
    public void Click_OpensAgents() => WithIsland(r =>
    {
        Finish(r);
        r.Click();
        Assert.Equal(IslandState.AgentActivity, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
        Assert.Null(r.Win.DoneTimeLeft);
    });

    [Theory]
    [InlineData("alert")]
    [InlineData("needs you")]
    [InlineData("done")]
    public void SomethingNewer_TakesItsPlaceAfterAFewSeconds_ForGood(string newer) => WithIsland(r =>
    {
        Finish(r);
        if (newer == "alert")
            r.Queue.Enqueue(new IslandNotification { Title = "Low Battery", Kind = NotificationKind.Battery, Duration = TimeSpan.FromMinutes(1) });
        else
            r.Send("codex", "b", newer == "done" ? "Stop" : "PermissionRequest");
        r.Pump();
        Assert.Equal("CLAUDE DONE", r.Board);
        Assert.InRange(Left(r), 0.1, 3);

        string expected = newer switch { "alert" => "(card)", "done" => "CODEX DONE", _ => "CODEX NEEDS YOU" };
        r.WaitFor(() => r.Board == expected);
        Assert.Equal(expected, r.Board);
        Assert.DoesNotContain("Claude", r.Queue.ActiveNotification!.Title);
        Assert.Equal(0, r.Queue.PendingCount);
    });

    [Fact]
    public void ItDoesNotKeepAWaitingAgentHiddenForAMinute() => WithIsland(r =>
    {
        r.Send("codex", "b", "PermissionRequest");
        Assert.Equal("CODEX NEEDS YOU", r.Board);
        Finish(r);
        Assert.InRange(Left(r), 0.1, 3);
        r.WaitFor(() => r.Board == "CODEX NEEDS YOU");
        Assert.Equal("CODEX NEEDS YOU", r.Board);
    });

    [Fact]
    public void ItLeavesSoon_WhenTheAgentIsWorkingAgain() => WithIsland(r =>
    {
        Finish(r);
        r.Send("claude", "a", "UserPromptSubmit");
        Assert.True(Left(r) <= 3);
    });

    [Fact]
    public void ItLeavesSoon_WhenAPanelWasOpen() => WithIsland(r =>
    {
        r.States.TransitionTo(IslandState.Calendar);
        r.Send("codex", "b", "Stop");
        Assert.Equal("CODEX DONE", r.Board);
        Assert.True(Left(r) <= 3);
        r.TimeUp();
        Assert.Equal(IslandState.Calendar, r.States.CurrentState);
    });

    [Fact]
    public void WithoutAnimations_ItIsGreenAndInPlaceAtOnce() => WithIsland(r =>
    {
        Finish(r);
        Assert.False(r.Win.FlapBoard.IsFlipping);
        Assert.Equal(1, r.Win.FlapBoard.Filled);
        Assert.Null(r.Win.HostRootGrid.RenderTransform as TranslateTransform);
    });

    [Fact]
    public void ItDropsInWithOneSmallDip_ThenFlips_ThenStandsStill() => WithIsland(r =>
    {
        r.Win.WindowStartupLocation = WindowStartupLocation.Manual;
        r.Win.ShowActivated = r.Win.ShowInTaskbar = false;
        r.Win.Left = r.Win.Top = -5000;
        r.Win.Show();
        r.Wait(300);
        Finish(r);

        var heights = new List<double>();
        double Y() => (r.Win.HostRootGrid.RenderTransform as TranslateTransform)?.Y ?? 0;
        r.WaitFor(() => { return Y() != 0; });
        for (int i = 0; i < 60; i++) { heights.Add(Y()); r.Wait(15); }
        Assert.True(heights.Min() < -20);
        Assert.InRange(heights.Max(), 1, 5.01);
        Assert.Equal(0, heights[^1]);

        r.WaitFor(() => !r.Win.FlapBoard.IsFlipping);
        Assert.Equal(1, r.Win.FlapBoard.Filled);
        r.Wait(1500);
        Assert.False(r.Win.FlapBoard.IsFlipping);
        Assert.Equal(0, Y());
        Assert.InRange(Left(r), 50, 60);
    }, animate: true);

    [Fact]
    public void OnlyTheDoneWordTurnsGreen_WithDarkLetters() => WpfTestHost.Run(() =>
    {
        static (Color Name, Color Word) Tiles(bool fill)
        {
            var board = new SplitFlapBoard();
            board.Show("CLAUDE", "DONE", SplitFlapBoard.Green, animate: false, fill: fill);
            board.Measure(new Size(400, 40));
            board.Arrange(new Rect(board.DesiredSize));
            var picture = new RenderTargetBitmap((int)board.Width, 26, 96, 96, PixelFormats.Pbgra32);
            picture.Render(board);
            Color At(int x)
            {
                var p = new byte[4];
                picture.CopyPixels(new Int32Rect(x, 4, 1, 1), p, 4, 0);
                return Color.FromRgb(p[2], p[1], p[0]);
            }
            return (At(9), At((int)board.Width - 3)); // near the top edge, clear of the letters
        }
        var green = ((SolidColorBrush)SplitFlapBoard.Green).Color;
        var done = Tiles(fill: true);
        Assert.Equal(green, done.Word);
        Assert.NotEqual(green, done.Name);
        Assert.NotEqual(green, Tiles(fill: false).Word); // the other boards keep dark tiles
    });
}
