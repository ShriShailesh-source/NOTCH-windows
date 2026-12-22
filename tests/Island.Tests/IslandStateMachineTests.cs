using Island.Core.Models;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public class IslandStateMachineTests
{
    [Fact]
    public void InitialState_IsCompact()
    {
        var sm = new IslandStateMachine();
        Assert.Equal(IslandState.Compact, sm.CurrentState);
    }

    [Fact]
    public void ToggleCompactOrHub_OpensMedia_WhenMediaActive()
    {
        var sm = new IslandStateMachine();
        sm.ToggleCompactOrHub(hasActiveMedia: true);
        Assert.Equal(IslandState.Media, sm.CurrentState);

        sm.ToggleCompactOrHub(hasActiveMedia: true);
        Assert.Equal(IslandState.Compact, sm.CurrentState);
    }

    [Fact]
    public void ToggleCompactOrHub_OpensExpandedHub_WhenNoMedia()
    {
        var sm = new IslandStateMachine();
        sm.ToggleCompactOrHub(hasActiveMedia: false);
        Assert.Equal(IslandState.ExpandedHub, sm.CurrentState);
    }

    [Fact]
    public void Notification_RestoresPreviousNonNotificationState()
    {
        var sm = new IslandStateMachine();
        sm.TransitionTo(IslandState.Calendar);
        sm.TransitionTo(IslandState.Notification);
        Assert.Equal(IslandState.Notification, sm.CurrentState);

        sm.RestoreFromNotification();
        Assert.Equal(IslandState.Calendar, sm.CurrentState);
    }

    [Fact]
    public void GetTargetGeometry_RespectsCompactMediaExpansion()
    {
        var settings = new AppSettings { CompactWidth = 180, CompactHeight = 36 };
        var idle = IslandStateMachine.GetTargetGeometry(IslandState.Compact, settings, hasActiveMedia: false);
        var playing = IslandStateMachine.GetTargetGeometry(IslandState.Compact, settings, hasActiveMedia: true);

        Assert.Equal(180, idle.Width);
        Assert.True(playing.Width > idle.Width);
        Assert.Equal(18, idle.CornerRadius);
    }
}
