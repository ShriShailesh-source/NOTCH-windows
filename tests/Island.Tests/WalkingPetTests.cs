using System.Windows;
using System.Windows.Interop;
using Island.App.Controls;
using Island.App.Themes;
using Island.Core.Interop;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

public sealed class WalkingPetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "island-petwalk-" + Guid.NewGuid().ToString("N"));

    public WalkingPetTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private void WithIsland(Action<IslandRig> test, Action<AppSettings>? change = null) => IslandRig.Run(_dir, r =>
    {
        Assert.False(ThemePalette.IsSystemReducedMotionEnabled(), "Windows animations are off on this PC, so the walking pet can't be tested");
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
        Assert.False(r.Win.IsPetWalking);
        r.Win.EndAgentPillTimeForTest();
        r.Wait(600); // the slide
    }

    [Theory]
    [InlineData(1920)]
    [InlineData(3840)]
    [InlineData(300)]
    public void TheWalk_StaysInsideTheStrip_IsSlow_AndCoversBothEnds(double width)
    {
        double min = double.MaxValue, max = 0, leftmost = 0, rightmost = 0;
        var last = PetSwing.At(0, width);
        Assert.InRange(last.LeftX, width / 2 - 45, width / 2 + 10);
        for (double t = 0; t < width / 3; t += 0.04)
        {
            var p = PetSwing.At(t, width);
            Assert.InRange(p.LeftX, 0, width - PetSwing.PawSize);
            Assert.InRange(p.RightX, 0, width - PetSwing.PawSize);
            Assert.True(p.RightX - p.LeftX >= PetSwing.PawSize, "the paws overlap");
            Assert.InRange(p.LeftY, 0, PetSwing.StripHeight - PetSwing.PawSize + 0.001);
            Assert.InRange(p.RightY, 0, PetSwing.StripHeight - PetSwing.PawSize + 0.001);
            Assert.InRange(Math.Abs(p.LeftX - last.LeftX), 0, 4); // never jumps, turning included
            Assert.InRange(Math.Abs(p.RightX - last.RightX), 0, 4);

            // The head stays between the paws, clear of the ends, and its lowest point inside the strip
            Assert.InRange(p.HeadX - PetSwing.HeadWidth / 2, 0, width - PetSwing.HeadWidth);
            Assert.InRange(p.HeadX, p.LeftX + PetSwing.HeadWidth / 2, p.RightX + PetSwing.PawSize - PetSwing.HeadWidth / 2);
            Assert.InRange(Math.Abs(p.HeadX - last.HeadX), 0, 2);
            Assert.InRange(Math.Abs(p.Lean), 0, PetSwing.MaxLean);
            Assert.InRange(Math.Abs(p.Lean - last.Lean), 0, 3);
            double lean = p.Lean * Math.PI / 180, half = PetSwing.HeadWidth / 2;
            Assert.True(5 * Math.Cos(lean) + Math.Sqrt(Math.Pow(half * Math.Sin(lean), 2) + Math.Pow(11 * Math.Cos(lean), 2)) <= PetSwing.StripHeight);
            leftmost = Math.Min(leftmost, p.Lean);
            rightmost = Math.Max(rightmost, p.Lean);
            min = Math.Min(min, p.LeftX);
            max = Math.Max(max, p.RightX);
            last = p;
        }
        Assert.True(leftmost < -6 && rightmost > 6, "he should swing to both sides");
        Assert.InRange(min, 0, 1);
        Assert.InRange(max, width - PetSwing.PawSize - 13, width);
    }

    [Fact]
    public void HeGoesOut_OnceThePillHasTucked_AndTheBigPetStepsAside() => WithIsland(r =>
    {
        Assert.True(AppSettings.Default.WalkingPetEnabled);
        Assert.False(new AppSettings { WalkingPetEnabled = false }.Clone().WalkingPetEnabled);
        Start(r);
        Assert.True(r.Win.IsTucked);
        Assert.True(r.Win.IsPetWalking);
        Assert.Equal(Visibility.Hidden, r.Win.Peeker.Visibility);
    });

    [Fact]
    public void HeComesOutOnce_AfterThePillHasSlidAway() => WithIsland(r =>
    {
        r.Send("claude", "a", "UserPromptSubmit");
        r.Win.EndAgentPillTimeForTest();
        AssertComesOutOnce(r);

        r.Win.HoverTuckedForTest(true);
        r.Wait(600);
        r.Win.HoverTuckedForTest(false);
        AssertComesOutOnce(r);
    });

    private static void AssertComesOutOnce(IslandRig r)
    {
        Assert.True(r.Win.IsTucked);
        Assert.False(r.Win.IsPetWalking, "he came out before the pill had gone");
        bool before = false;
        int changes = 0;
        for (int i = 0; i < 40; i++)
        {
            r.Win.RefreshAgentElapsedTick();
            if (r.Win.IsPetWalking != before)
                changes++;
            before = r.Win.IsPetWalking;
            r.Wait(20);
        }
        Assert.True(before);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void WithThePillKeptOnScreen_HeGoesOutAfterItsTime() => WithIsland(r =>
    {
        Start(r);
        r.Win.RefreshAgentElapsedTick();
        Assert.False(r.Win.IsTucked);
        Assert.True(r.Win.IsPetWalking);
    }, s => s.KeepAgentPillVisible = true);

    [Fact]
    public void Finishing_StopsHimForGood() => WithIsland(r =>
    {
        Start(r);
        r.Send("claude", "a", "Stop");
        Assert.False(r.Win.IsPetWalking);
        Assert.Equal("CLAUDE DONE", r.Board);
        r.TimeUp();
        r.Wait(500);
        r.Win.RefreshAgentElapsedTick();
        Assert.False(r.Win.IsPetWalking);
        Assert.Equal(Visibility.Visible, r.Win.Peeker.Visibility);
    });

    [Fact]
    public void NeedingYou_StopsHim_AlsoAfterTheBoardIsPutAway() => WithIsland(r =>
    {
        Start(r);
        r.Send("claude", "a", "PermissionRequest");
        Assert.False(r.Win.IsPetWalking);
        Assert.Equal("CLAUDE NEEDS YOU", r.Board);
        Assert.True(r.Win.DismissWaitingBoard());
        r.Wait(700);
        Assert.False(r.Win.IsPetWalking);

        r.Send("claude", "a", "PostToolUse", ",\"tool_name\":\"Edit\""); // answered, so back to work
        r.WaitFor(() => r.Win.IsPetWalking);
        Assert.True(r.Win.IsPetWalking);
    });

    public static TheoryData<string> Reasons => new() { "switch", "pet", "animations", "reduced" };

    [Theory]
    [MemberData(nameof(Reasons))]
    public void HeStaysIn_WhenTurnedOff(string off) => WithIsland(r =>
    {
        Start(r);
        r.Win.RefreshAgentElapsedTick();
        Assert.True(r.Win.IsTucked);
        Assert.False(r.Win.IsPetWalking);
    }, s =>
    {
        s.WalkingPetEnabled = off != "switch";
        s.PetEnabled = off != "pet";
        s.AnimationsEnabled = off != "animations";
        s.ReducedMotion = off == "reduced";
    });

    [Fact]
    public void HisWindow_LetsClicksThrough_AndNeverTakesFocus() => WpfTestHost.Run(() =>
    {
        var pet = new WalkingPet();
        try
        {
            pet.Walk(new PixelRect(-6000, -3000, -4100, -2000), 1.25);
            Assert.True(pet.IsWalking);
            var hwnd = new WindowInteropHelper(pet).Handle;
            long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            foreach (int flag in new[] { NativeMethods.WS_EX_TRANSPARENT, NativeMethods.WS_EX_NOACTIVATE, NativeMethods.WS_EX_TOOLWINDOW, NativeMethods.WS_EX_TOPMOST })
                Assert.True((style & flag) != 0, $"style {flag:X} is missing");
            Assert.True(NativeMethods.GetWindowRect(hwnd, out var at));
            Assert.Equal((-6000, -3000, 1900, 18), (at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top));
            Assert.NotEqual(hwnd, NativeMethods.GetForegroundWindow());

            pet.Rest();
            Assert.False(pet.IsWalking);
            Assert.False(pet.IsVisible);
        }
        finally
        {
            pet.Close();
        }
    });
}
