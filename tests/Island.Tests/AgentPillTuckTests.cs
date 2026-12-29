using System.Windows;
using Island.App.Views;
using Island.Core.Models;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public sealed class AgentPillTuckTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "island-tuck-" + Guid.NewGuid().ToString("N"));

    public AgentPillTuckTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private const string Bash = ",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"cd src\"}";
    private const string Edit = ",\"tool_name\":\"Edit\"";

    private void WithIsland(Action<IslandRig> test, Action<AppSettings>? change = null) => IslandRig.Run(_dir, r =>
    {
        r.Win.AgentPillTime = TimeSpan.FromMinutes(1);
        test(r);
    }, s =>
    {
        s.AgentNotifyOnStart = false;
        s.AgentNotifyOnFileEdit = false;
        change?.Invoke(s);
    });

    private static void Start(IslandRig r)
    {
        r.Send("claude", "a", "UserPromptSubmit");
        Assert.False(r.Win.IsTucked);
        Assert.True(r.Win.QaHasAutoRevealActivity());
        r.Win.EndAgentPillTimeForTest();
    }

    [Fact]
    public void ThePillShowsForFourSeconds_AndTheSwitchIsOffByDefault() => IslandRig.Run(_dir, r =>
    {
        Assert.Equal(TimeSpan.FromSeconds(4), r.Win.AgentPillTime);
        Assert.False(AppSettings.Default.KeepAgentPillVisible);
        Assert.True(new AppSettings { KeepAgentPillVisible = true }.Clone().KeepAgentPillVisible);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Working_TucksAway_LeavingOnlyThePetOrASliver(bool pet) => WithIsland(r =>
    {
        Start(r);
        Assert.True(r.Win.IsTucked);
        Assert.False(r.Win.QaHasAutoRevealActivity());
        Assert.Equal(IslandState.Compact, r.States.CurrentState);

        // The pill's lower edge sits at the top of the screen, 10 below where the island normally starts
        double screenTop = 26 - r.Settings.TopMarginPx / 1.0;
        double pillBottom = r.Win.CapsuleRoot.Margin.Top + r.Win.CapsuleRoot.Height + r.Win.HostRootGrid.RenderTransform.Value.OffsetY;
        Assert.InRange(pillBottom - screenTop, pet ? -8 : -4, pet ? 8 : 12); // the monitor's scale moves it a little
        Assert.Equal(pet ? Visibility.Visible : Visibility.Collapsed, r.Win.Peeker.Visibility);
        Assert.False(r.Win.AgentComet.Active);
    }, s => s.PetEnabled = pet);

    [Fact]
    public void NewSteps_DoNotBringItBack_ButANewTurnDoes() => WithIsland(r =>
    {
        Start(r);
        foreach (var (hook, extra) in new[] { ("PreToolUse", Bash), ("PostToolUse", Bash), ("PreToolUse", Edit), ("PostToolUse", Edit) })
        {
            r.Send("claude", "a", hook, extra);
            Assert.True(r.Win.IsTucked);
        }

        r.Send("claude", "a", "Stop");
        Assert.Equal("CLAUDE DONE", r.Board);
        Assert.False(r.Win.IsTucked);
        r.TimeUp();
        Assert.False(r.Win.IsTucked);

        Start(r);
        Assert.True(r.Win.IsTucked);

        // Another agent starting shows it again too
        r.Send("codex", "b", "UserPromptSubmit");
        Assert.False(r.Win.IsTucked);
    });

    [Fact]
    public void Hovering_ShowsThePill_AndLeavingTucksItAgain() => WithIsland(r =>
    {
        Start(r);
        r.Win.HoverTuckedForTest(true);
        Assert.False(r.Win.IsTucked);
        Assert.Equal(IslandState.Compact, r.States.CurrentState); // the pill, not the panel
        Assert.Equal(1, r.Win.CapsuleClipLayer.Opacity);
        r.Send("claude", "a", "PreToolUse", Bash);
        Assert.False(r.Win.IsTucked);

        r.Win.HoverTuckedForTest(false);
        Assert.True(r.Win.IsTucked);
    });

    [Fact]
    public void BoardsStillPopUp_AndItTucksStraightAfterwards() => WithIsland(r =>
    {
        Start(r);
        r.Send("claude", "a", "PermissionRequest");
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        Assert.False(r.Win.IsTucked);
        Assert.Equal(1, r.Win.CapsuleClipLayer.Opacity);

        r.Send("claude", "a", "PostToolUse", Edit);
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.True(r.Win.IsTucked);

        r.FinishTimer();
        Assert.Equal("TIME'S UP", r.Board);
        r.Click();
        Assert.True(r.Win.IsTucked);
    });

    [Fact]
    public void ARunningTimerKeepsThePill() => WithIsland(r =>
    {
        Start(r);
        r.Timer.StartPreset(5);
        r.Pump();
        Assert.False(r.Win.IsTucked);
        r.Send("claude", "a", "PreToolUse", Bash);
        Assert.False(r.Win.IsTucked);
        r.Timer.StopAndClear();
        r.Pump();
        Assert.True(r.Win.IsTucked);
    });

    [Fact]
    public void WithTheSwitchOn_ThePillStays() => WithIsland(r =>
    {
        Start(r);
        Assert.False(r.Win.IsTucked);
        Assert.True(r.Win.QaHasAutoRevealActivity());
    }, s => s.KeepAgentPillVisible = true);

    [Fact]
    public void AStartCard_DoesNotUseUpThePillsTime() => WithIsland(r =>
    {
        r.Win.AgentPillTime = TimeSpan.FromSeconds(2);
        r.Send("claude", "a", "SessionStart");
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        r.Wait(2100);
        r.TimeUp();
        Assert.Equal(IslandState.Compact, r.States.CurrentState);
        Assert.False(r.Win.IsTucked);
        r.WaitFor(() => r.Win.IsTucked); // on its own, by its timer
        Assert.True(r.Win.IsTucked);
    }, s => s.AgentNotifyOnStart = true);
}
