using System.Windows;
using System.Windows.Interop;
using Island.App.Controls;
using Island.App.Themes;
using Island.Core.Interop;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

public sealed class WalkingPawsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "island-paws-" + Guid.NewGuid().ToString("N"));

    public WalkingPawsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void WithIsland(Action<IslandRig> test, Action<AppSettings>? change = null) => IslandRig.Run(_dir, r =>
    {
        Assert.False(ThemePalette.IsSystemReducedMotionEnabled(), "Windows animations are off on this PC, so the paws can't be tested");
        r.Win.AgentPillTime = TimeSpan.FromMinutes(1);
        test(r);
    }, s =>
    {
        s.AnimationsEnabled = true;
        s.AgentNotifyOnStart = false;
        change?.Invoke(s);
    });

    private static void Start(IslandRig r)
    {
        r.Send("claude", "a", "UserPromptSubmit");
        Assert.False(r.Win.ArePawsOut);
        r.Win.EndAgentPillTimeForTest();
        r.Wait(600); // the slide
    }

    [Theory]
    [InlineData(1920)]
    [InlineData(3840)]
    [InlineData(300)]
    public void TheWalk_StaysInsideTheStrip_IsSlow_AndCoversBothEnds(double width)
    {
        double min = double.MaxValue, max = 0;
        var last = PawWalk.At(0, width);
        Assert.InRange(last.LeftX, width / 2 - 45, width / 2 + 10);
        for (double t = 0; t < width / 5; t += 0.04)
        {
            var p = PawWalk.At(t, width);
            Assert.InRange(p.LeftX, 0, width - PawWalk.PawSize);
            Assert.InRange(p.RightX, 0, width - PawWalk.PawSize);
            Assert.True(p.RightX - p.LeftX >= PawWalk.PawSize, "the paws overlap");
            Assert.InRange(p.LeftY, 0, PawWalk.StripHeight - PawWalk.PawSize + 0.001);
            Assert.InRange(p.RightY, 0, PawWalk.StripHeight - PawWalk.PawSize + 0.001);
            Assert.InRange(Math.Abs(p.LeftX - last.LeftX), 0, 4); // never jumps, turning included
            Assert.InRange(Math.Abs(p.RightX - last.RightX), 0, 4);
            min = Math.Min(min, p.LeftX);
            max = Math.Max(max, p.RightX);
            last = p;
        }
        Assert.InRange(min, 0, 1);
        Assert.InRange(max, width - PawWalk.PawSize - 19, width);
    }

    [Fact]
    public void ThePawsGoOut_OnceThePillHasTucked_AndThePetStepsAside() => WithIsland(r =>
    {
        Assert.True(AppSettings.Default.WalkingPawsEnabled);
        Assert.False(new AppSettings { WalkingPawsEnabled = false }.Clone().WalkingPawsEnabled);
        Start(r);
        Assert.True(r.Win.IsTucked);
        Assert.True(r.Win.ArePawsOut);
        Assert.Equal(Visibility.Hidden, r.Win.Peeker.Visibility);
    });

    [Fact]
    public void WithThePillKeptOnScreen_TheyGoOutAfterItsTime() => WithIsland(r =>
    {
        Start(r);
        r.Win.RefreshAgentElapsedTick();
        Assert.False(r.Win.IsTucked);
        Assert.True(r.Win.ArePawsOut);
    }, s => s.KeepAgentPillVisible = true);

    [Fact]
    public void Finishing_StopsThemForGood() => WithIsland(r =>
    {
        Start(r);
        r.Send("claude", "a", "Stop");
        Assert.False(r.Win.ArePawsOut);
        Assert.Equal("CLAUDE DONE", r.Board);
        r.TimeUp();
        r.Wait(500);
        r.Win.RefreshAgentElapsedTick();
        Assert.False(r.Win.ArePawsOut);
        Assert.Equal(Visibility.Visible, r.Win.Peeker.Visibility);
    });

    [Fact]
    public void NeedingYou_StopsThem_AlsoAfterTheBoardIsPutAway() => WithIsland(r =>
    {
        Start(r);
        r.Send("claude", "a", "PermissionRequest");
        Assert.False(r.Win.ArePawsOut);
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        Assert.True(r.Win.DismissWaitingBoard());
        r.Wait(700);
        Assert.False(r.Win.ArePawsOut);

        r.Send("claude", "a", "PostToolUse", ",\"tool_name\":\"Edit\""); // answered, so back to work
        r.WaitFor(() => r.Win.ArePawsOut);
        Assert.True(r.Win.ArePawsOut);
    });

    public static TheoryData<string> Reasons => new() { "switch", "pet", "animations", "reduced" };

    [Theory]
    [MemberData(nameof(Reasons))]
    public void TheyStayIn_WhenTurnedOff(string off) => WithIsland(r =>
    {
        Start(r);
        r.Win.RefreshAgentElapsedTick();
        Assert.True(r.Win.IsTucked);
        Assert.False(r.Win.ArePawsOut);
    }, s =>
    {
        s.WalkingPawsEnabled = off != "switch";
        s.PetEnabled = off != "pet";
        s.AnimationsEnabled = off != "animations";
        s.ReducedMotion = off == "reduced";
    });

    [Fact]
    public void TheirWindow_LetsClicksThrough_AndNeverTakesFocus() => WpfTestHost.Run(() =>
    {
        var paws = new WalkingPaws();
        try
        {
            paws.Walk(new PixelRect(-6000, -3000, -4100, -2000), 1.25);
            Assert.True(paws.IsWalking);
            var hwnd = new WindowInteropHelper(paws).Handle;
            long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            foreach (int flag in new[] { NativeMethods.WS_EX_TRANSPARENT, NativeMethods.WS_EX_NOACTIVATE, NativeMethods.WS_EX_TOOLWINDOW, NativeMethods.WS_EX_TOPMOST })
                Assert.True((style & flag) != 0, $"style {flag:X} is missing");
            Assert.True(NativeMethods.GetWindowRect(hwnd, out var at));
            Assert.Equal((-6000, -3000, 1900, 14), (at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top));
            Assert.NotEqual(hwnd, NativeMethods.GetForegroundWindow());

            paws.Rest();
            Assert.False(paws.IsWalking);
            Assert.False(paws.IsVisible);
        }
        finally
        {
            paws.Close();
        }
    });
}
