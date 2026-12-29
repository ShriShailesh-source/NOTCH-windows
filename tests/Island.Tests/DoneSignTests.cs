using System.Windows;
using System.Windows.Input;
using Island.App.Controls;
using Island.Core.Models;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

/// <summary>With the pet on, he drops down under a small pill with a DONE sign, waves it and climbs back up.</summary>
public sealed class DoneSignTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-donesign").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private void WithIsland(Action<IslandRig> test, bool animate = false, bool pet = true) => IslandRig.Run(_dir, r =>
    {
        r.Win.PointerOnSignForTest = () => false;
        if (animate)
        {
            r.Win.WindowStartupLocation = WindowStartupLocation.Manual;
            r.Win.ShowActivated = r.Win.ShowInTaskbar = false;
            r.Win.Left = r.Win.Top = -5000;
            r.Win.Show();
            r.Wait(200);
        }
        test(r);
    }, s => { s.AnimationsEnabled = animate; s.PetEnabled = pet; });

    private static void Finish(IslandRig r, string agent = "claude")
    {
        r.Send(agent, agent, "UserPromptSubmit");
        r.Send(agent, agent, "Stop");
    }

    private static bool IsUp(IslandRig r) => r.Win.DoneSign.Visibility == Visibility.Visible;
    private static double Left(IslandRig r) => r.Win.DoneTimeLeft!.Value.TotalSeconds;

    [Theory]
    [InlineData("claude", "CLAUDE")]
    [InlineData("codex", "CODEX")]
    [InlineData("antigravity", "ANTIGRAVITY")]
    [InlineData("chatgpt", "CHATGPT")]
    public void ASmallPillNamesTheAgent_AndHeIsTheOnlyPet(string source, string name) => WithIsland(r =>
    {
        r.Send(source, "a", "Stop", ",\"state\":\"Completed\"");
        Assert.True(IsUp(r));
        Assert.Equal((name, Visibility.Visible), (r.Win.DoneNameText.Text, r.Win.DoneNameText.Visibility));
        Assert.Equal(Visibility.Collapsed, r.Win.FlapBoard.Visibility);
        Assert.Equal(Visibility.Collapsed, r.Win.NotificationCard.Visibility);
        Assert.Equal(32, r.Win.CapsuleRoot.Height);
        Assert.InRange(r.Win.CapsuleRoot.Width, 60, 150);
        Assert.NotEqual(Visibility.Visible, r.Win.Peeker.Visibility);
        Assert.False(r.Win.IsPetWalking);
        Assert.InRange(Left(r), 9, 10);
    });

    [Fact]
    public void WithoutAnimations_HeHangsStill_AndTheUsualPetReturnsAfterwards() => WithIsland(r =>
    {
        r.Win.SignStays = TimeSpan.FromSeconds(1);
        Finish(r);
        Assert.Equal((0, 0), (r.Win.DoneSign.Drop, r.Win.DoneSign.Tilt));
        r.Wait(300);
        Assert.Equal((0, 0), (r.Win.DoneSign.Drop, r.Win.DoneSign.Tilt));
        r.WaitFor(() => r.States.CurrentState == IslandState.Compact);
        Assert.False(IsUp(r));
        Assert.Null(r.Queue.ActiveNotification);
        Assert.Equal(Visibility.Visible, r.Win.Peeker.Visibility);
    });

    [Fact]
    public void HeDropsWithOneDip_WavesForThreeSeconds_HoldsStill_AndClimbsBeforeThePillCloses() => WithIsland(r =>
    {
        r.Win.SignStays = TimeSpan.FromSeconds(5);
        Finish(r);
        var seen = new List<(double Drop, double Tilt)>();
        r.WaitFor(() =>
        {
            seen.Add((r.Win.DoneSign.Drop, r.Win.DoneSign.Tilt));
            return seen.Count > 20 && seen[^1] == (0, 0) && seen[^2] == (0, 0);
        });
        Assert.True(seen.Min(s => s.Drop) < -40);
        Assert.InRange(seen.Max(s => s.Drop), 0.5, 5.01);
        Assert.InRange(seen.Max(s => s.Tilt), 3, 6.01);
        Assert.InRange(seen.Min(s => s.Tilt), -6.01, -3);
        r.Wait(300);
        Assert.Equal((0, 0), (r.Win.DoneSign.Drop, r.Win.DoneSign.Tilt));

        r.WaitFor(() => r.Win.DoneSign.IsClimbing);
        Assert.True(r.Win.DoneSign.IsClimbing);
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        r.WaitFor(() => r.States.CurrentState == IslandState.Compact);
        Assert.False(IsUp(r));
        Assert.Null(r.Queue.ActiveNotification);
    }, animate: true);

    [Fact]
    public void ItStaysWhileThePointerIsOnIt_ThenClosesSoonAfterItLeaves() => WithIsland(r =>
    {
        bool on = true;
        r.Win.PointerOnSignForTest = () => on;
        r.Win.SignStays = TimeSpan.FromMilliseconds(300);
        Finish(r);
        r.Wait(1200);
        Assert.True(IsUp(r));
        on = false;
        r.Win.OnSignPointerChanged();
        Assert.InRange(Left(r), 0, 0.5);
        r.WaitFor(() => r.States.CurrentState == IslandState.Compact);
        Assert.False(IsUp(r));
    });

    [Fact]
    public void PointingAtItEarly_DoesNotCloseItEarly() => WithIsland(r =>
    {
        Finish(r);
        r.Wait(700);
        r.Win.PointerEnteredDone(r.Win.DoneCursor.X + 40, r.Win.DoneCursor.Y);
        r.Win.OnSignPointerChanged();
        Assert.True(Left(r) > 7);
    });

    [Fact]
    public void ClickingHim_OpensAgents_AlsoWhileHeClimbs() => WithIsland(r =>
    {
        foreach (bool climbing in new[] { false, true })
        {
            r.Win.SignStays = TimeSpan.FromMilliseconds(climbing ? 100 : 10_000);
            Finish(r);
            if (climbing)
                r.WaitFor(() => r.Win.DoneSign.IsClimbing);
            Assert.Equal(climbing, r.Win.DoneSign.IsClimbing);
            r.Win.DoneSign.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
            r.Wait(500);
            Assert.Equal(IslandState.AgentActivity, r.States.CurrentState);
            Assert.False(IsUp(r));
            r.States.TransitionTo(IslandState.Compact);
            r.Pump();
        }
    }, animate: true);

    [Fact]
    public void WithThePetOff_TheBoardComesInstead() => WithIsland(r =>
    {
        Finish(r);
        Assert.False(IsUp(r));
        Assert.Equal(Visibility.Collapsed, r.Win.DoneNameText.Visibility);
        Assert.Equal(Visibility.Visible, r.Win.FlapBoard.Visibility);
        Assert.Equal("CLAUDE DONE", r.Board);
        Assert.True(Left(r) > 50);
    }, pet: false);

    [Fact]
    public void ABoardThatNeedsYou_TakesHisPlace() => WithIsland(r =>
    {
        Finish(r);
        r.Send("codex", "b", "PermissionRequest");
        Assert.True(IsUp(r));
        Assert.InRange(Left(r), 0.1, 3);
        r.WaitFor(() => !IsUp(r));
        Assert.Equal("CODEX NEEDS YOU", r.Board);
        Assert.Equal(Visibility.Visible, r.Win.FlapBoard.Visibility);
        Assert.Equal(Visibility.Collapsed, r.Win.DoneNameText.Visibility);
        Assert.Equal(42, r.Win.CapsuleRoot.Height);
    });
}
