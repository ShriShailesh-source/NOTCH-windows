using System.Windows;
using Island.App.Views;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public sealed class FullscreenSilenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "island-full-" + Guid.NewGuid().ToString("N"));

    public FullscreenSilenceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void WithIsland(Action<IslandRig> test, bool animations = false) => IslandRig.Run(_dir, r =>
    {
        r.Win.AgentPillTime = TimeSpan.FromMinutes(1);
        test(r);
    }, s => s.AnimationsEnabled = animations);

    private static void Enter(IslandRig r)
    {
        r.Win.TriggerFullscreenForQa(true);
        AssertNothingShows(r);
    }

    private static void Leave(IslandRig r)
    {
        r.Win.TriggerFullscreenForQa(false);
        r.Pump();
        Assert.Equal(Visibility.Visible, r.Win.HostRootGrid.Visibility);
    }

    private static void AssertNothingShows(IslandRig r)
    {
        r.Pump();
        Assert.Equal(Visibility.Hidden, r.Win.HostRootGrid.Visibility);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.False(r.Win.IsPetWalking);
        Assert.False(r.Win.QaHasAutoRevealActivity());
    }

    [Theory]
    [InlineData(NotificationPriority.Low)]
    [InlineData(NotificationPriority.Normal)]
    [InlineData(NotificationPriority.High)]
    public void NoAlertShows_WhateverItsPriority_NorAfterwards(NotificationPriority priority) => WithIsland(r =>
    {
        Enter(r);
        r.Queue.Enqueue(new IslandNotification { Title = "Low Battery", Kind = NotificationKind.Battery, Priority = priority });
        AssertNothingShows(r);
        Leave(r);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
    });

    [Fact]
    public void ADoneAlert_IsDropped_WhetherItCameBeforeOrDuring() => WithIsland(r =>
    {
        r.Send("claude", "a", "UserPromptSubmit");
        r.Send("claude", "a", "Stop");
        Assert.Equal("CLAUDE DONE", r.Board);
        Enter(r);
        r.Send("codex", "b", "UserPromptSubmit");
        r.Send("codex", "b", "Stop");
        AssertNothingShows(r);
        Leave(r);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.Null(r.Queue.ActiveNotification);
        Assert.Equal(0, r.Queue.PendingCount);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAgentStillWaiting_ShowsAfterwards(bool before) => WithIsland(r =>
    {
        r.Send("claude", "a", "UserPromptSubmit");
        if (!before)
            Enter(r);
        r.Send("claude", "a", "PermissionRequest");
        if (before)
            Enter(r);
        AssertNothingShows(r);
        r.Queue.Enqueue(new IslandNotification { Title = "Chat", Kind = NotificationKind.WindowsToast });
        AssertNothingShows(r);
        Leave(r);
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
    });

    [Fact]
    public void AnAgentAnsweredMeanwhile_DoesNotShowAfterwards() => WithIsland(r =>
    {
        r.Send("claude", "a", "UserPromptSubmit");
        Enter(r);
        r.Send("claude", "a", "PermissionRequest");
        r.Send("claude", "a", "PostToolUse", ",\"tool_name\":\"Edit\"");
        AssertNothingShows(r);
        Leave(r);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.True(r.Win.IsTucked); // still working, but its moment has passed
    });

    [Fact]
    public void AFinishedTimer_ShowsAfterwards_UnlessDismissedBefore() => WithIsland(r =>
    {
        Enter(r);
        r.FinishTimer();
        AssertNothingShows(r);
        Leave(r);
        Assert.Equal("TIME'S UP", r.Board);
        r.Click();
        Enter(r);
        Leave(r);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    });

    [Fact]
    public void ARunningTimerAnOpenPanelAndTheWalkingPet_AllGo() => WithIsland(r =>
    {
        r.Send("claude", "a", "UserPromptSubmit");
        r.Timer.StartPreset(5);
        r.Pump(); // the timer now holds the pill up
        r.Win.EndAgentPillTimeForTest();
        Assert.True(r.Win.IsPetWalking);
        r.States.TransitionTo(IslandState.ExpandedHub);
        r.Pump();
        Enter(r);
        r.Send("claude", "a", "PreToolUse", ",\"tool_name\":\"Edit\"");
        r.Win.RefreshAgentElapsedTick();
        r.Wait(500);
        AssertNothingShows(r);
        Leave(r);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
    }, animations: true);

    [Fact]
    public void Detector_KnowsGamesVideosAndMaximizedWindowsApart()
    {
        var screen = new PixelRect(0, 0, 1920, 1200);
        var aboveTaskbar = new PixelRect(0, 0, 1920, 1140);
        static bool Full(PixelRect window, PixelRect screen, long style, PixelRect work)
            => FullscreenDetectorService.EvaluateForegroundWindowCoversMonitor(window, screen, "Game", style, work);

        // Maximized, with the taskbar showing and with it set to hide
        Assert.False(Full(new PixelRect(-8, -8, 1928, 1148), screen, 0x15CF0000, aboveTaskbar));
        Assert.False(Full(new PixelRect(-8, -8, 1928, 1208), screen, 0x15CF0000, screen));
        // Borderless game, Chrome video, and a borderless game that kept a maximized frame but covers the taskbar
        Assert.True(Full(screen, screen, 0x94000000, aboveTaskbar));
        Assert.True(Full(screen, screen, 0x16000000, screen));
        Assert.True(Full(new PixelRect(-8, -8, 1928, 1208), screen, 0x15040000, aboveTaskbar));
        // On a second screen to the left
        var left = new PixelRect(-1920, 0, 0, 1080);
        Assert.True(Full(left, left, 0x94000000, new PixelRect(-1920, 0, 0, 1032)));
        Assert.False(Full(new PixelRect(-1920, 0, -400, 1080), left, 0x94000000, new PixelRect(-1920, 0, 0, 1032)));
    }
}
