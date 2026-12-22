using System.Windows;
using System.Windows.Threading;
using Island.App.Animation;
using Xunit;

namespace Island.Tests;

public sealed class MotionEngineTests
{
    private static T RunOnStaDispatcher<T>(Func<T> action)
    {
        T? result = default;
        Exception? error = null;
        var done = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            var win = new Window
            {
                Width = 8,
                Height = 8,
                Left = -9999,
                Top = -9999,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Opacity = 0.01
            };

            try
            {
                win.Show();
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                try { win.Close(); } catch { }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                done.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        done.Wait(TimeSpan.FromSeconds(15));

        if (error is not null)
            throw new InvalidOperationException("STA motion test failed", error);

        return result!;
    }

    private static void PumpDispatcher(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void AnimationsDisabled_SnapsImmediatelyWithoutStartingLoop()
    {
        var (settledCount, finalSnap, stillAnimating) = RunOnStaDispatcher(() =>
        {
            int settled = 0;
            var start = new SpringStateSnapshot(190, 34, 17, 1.0, 1.0, 0.45);
            SpringStateSnapshot last = start;
            var anim = new SpringAnimator(start, s => last = s, _ => settled++)
            {
                AnimationsEnabled = false
            };

            var target = new SpringStateSnapshot(484, 340, 34, 1.0, 1.0, 1.0);
            anim.AnimateTo(target, MotionProfile.Expansion);

            return (settled, last, anim.IsAnimating);
        });

        Assert.False(stillAnimating);
        Assert.Equal(1, settledCount);
        Assert.Equal(484, finalSnap.Width, 2);
        Assert.Equal(340, finalSnap.Height, 2);
        Assert.Equal(34, finalSnap.CornerRadius, 2);
    }

    [Fact]
    public void PrimeState_UpdatesCurrentSnapshotSilently_ThenEmergenceSettlesSmoothly()
    {
        var (steps, settledProfile, finalSnap, maxOvershootW) = RunOnStaDispatcher(() =>
        {
            var initial = new SpringStateSnapshot(190, 34, 17, 1.0, 1.0, 0.45);
            var recorded = new List<SpringStateSnapshot>();
            MotionProfile? settled = null;

            var anim = new SpringAnimator(initial, s => recorded.Add(s), p => settled = p)
            {
                AnimationsEnabled = true,
                SpeedMultiplier = 1.0
            };

            anim.PrimeState(new SpringStateSnapshot(171, 30.6, 17, 0.92, 0.0, 0.08));
            int stepsAfterPrime = recorded.Count;
            Assert.Equal(1, stepsAfterPrime);

            anim.AnimateTo(new SpringStateSnapshot(190, 34, 17, 1.0, 1.0, 0.45), MotionProfile.Emergence);
            PumpDispatcher(880);

            double maxW = recorded.Count == 0 ? 0 : recorded.Max(r => r.Width);
            return (recorded.Count, settled, anim.CurrentSnapshot, maxW);
        });

        Assert.True(steps >= 3, $"Expected multi-frame emergence, got {steps} steps.");
        Assert.Equal(MotionProfile.Emergence, settledProfile);
        Assert.InRange(finalSnap.Width, 189.4, 190.6);
        Assert.InRange(finalSnap.Opacity, 0.98, 1.0);
        Assert.InRange(finalSnap.Scale, 0.99, 1.02);
        Assert.True(maxOvershootW <= 194.0, $"Emergence overshoot too large: {maxOvershootW}");
    }

    [Fact]
    public void CollapseProfile_CriticallyDampedZeroWidthUndershoot()
    {
        var (minWidth, minOpacity, finalSnap, isAnimatingAtEnd) = RunOnStaDispatcher(() =>
        {
            var expanded = new SpringStateSnapshot(484, 340, 34, 1.0, 1.0, 1.0);
            var recorded = new List<SpringStateSnapshot>();
            var anim = new SpringAnimator(expanded, s => recorded.Add(s));

            var compact = new SpringStateSnapshot(190, 34, 17, 1.0, 1.0, 0.45);
            anim.AnimateTo(compact, MotionProfile.Collapse);
            PumpDispatcher(920);

            return (
                recorded.Min(r => r.Width),
                recorded.Min(r => r.Opacity),
                anim.CurrentSnapshot,
                anim.IsAnimating);
        });

        Assert.False(isAnimatingAtEnd);
        Assert.True(minWidth >= 186.0, $"Collapse should not visibly undershoot past compact width: {minWidth}");
        Assert.True(minOpacity >= 0.95);
        Assert.InRange(finalSnap.Width, 189.4, 190.6);
        Assert.InRange(finalSnap.Height, 33.4, 34.6);
    }

    [Fact]
    public void MidFlightInterrupt_RetargetsFromInstantaneousPositionWithoutSnapping()
    {
        var (midWidthBeforeReverse, immediateAfterReverse, finalWidth, isAnimatingAtEnd) = RunOnStaDispatcher(() =>
        {
            var expanded = new SpringStateSnapshot(484, 248, 34, 1.0, 1.0, 1.0);
            var anim = new SpringAnimator(expanded, _ => { });

            // Begin collapse
            anim.AnimateTo(new SpringStateSnapshot(190, 34, 17, 1.0, 1.0, 0.45), MotionProfile.Collapse);
            PumpDispatcher(85);
            double beforeReverse = anim.CurrentSnapshot.Width;

            // Reverse mid-flight back to expanded!
            anim.AnimateTo(expanded, MotionProfile.Expansion);
            double afterReverse = anim.CurrentSnapshot.Width;
            PumpDispatcher(860);

            return (beforeReverse, afterReverse, anim.CurrentSnapshot.Width, anim.IsAnimating);
        });

        Assert.True(midWidthBeforeReverse < 480.0 && midWidthBeforeReverse > 200.0, $"Unexpected mid-collapse width: {midWidthBeforeReverse}");
        Assert.Equal(midWidthBeforeReverse, immediateAfterReverse, 1);
        Assert.InRange(finalWidth, 483.0, 485.0);
        Assert.False(isAnimatingAtEnd);
    }

    [Fact]
    public void DisappearanceProfile_ReachesZeroOpacityAndReducedScaleSmoothly()
    {
        var (finalSnap, isAnimatingAtEnd) = RunOnStaDispatcher(() =>
        {
            var compact = new SpringStateSnapshot(190, 34, 17, 1.0, 1.0, 0.45);
            var anim = new SpringAnimator(compact, _ => { });

            anim.AnimateTo(new SpringStateSnapshot(176.7, 31.62, 17, 0.93, 0.0, 0.0), MotionProfile.Disappearance);
            PumpDispatcher(720);

            return (anim.CurrentSnapshot, anim.IsAnimating);
        });

        Assert.False(isAnimatingAtEnd);
        Assert.InRange(finalSnap.Opacity, 0.0, 0.03);
        Assert.InRange(finalSnap.Scale, 0.91, 0.95);
        Assert.InRange(finalSnap.ShadowStrength, 0.0, 0.03);
    }
}
