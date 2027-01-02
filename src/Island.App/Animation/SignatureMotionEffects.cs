using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Island.Core.Models;

namespace Island.App.Animation;

public enum ActivityVisualKind
{
    Neutral = 0,
    Download = 1,
    Agent = 2,
    System = 3,
    Notification = 4,
    Warning = 5,
    Error = 6
}

/// <summary>
/// Coordinated GPU-friendly signature effects for ISLAND v9.0:
/// - Aurora Edge: restrained activity-aware border/rim illumination
/// - Focus Pulse: lightweight opacity breathing strictly gated on active visibility
/// - Smooth Progress Interpolation + Completion Sweep
/// Zero permanent timers while idle.
/// </summary>
public static class SignatureMotionEffects
{
    private sealed class EffectState
    {
        public int PulseVersion;
        public int SweepVersion;
        public int EdgeVersion;
        public bool IsPulsing;
        public ActivityVisualKind LastEdgeKind;
        public double LastEdgeOpacity;
    }

    private static readonly ConditionalWeakTable<DependencyObject, EffectState> States = new();

    public static Brush ResolveActivityBrush(ActivityVisualKind kind, FrameworkElement where)
    {
        string key = kind switch
        {
            ActivityVisualKind.Download => "Brush.ActivityDownload",
            ActivityVisualKind.Agent => "Brush.ActivityAgent",
            ActivityVisualKind.System => "Brush.ActivitySystem",
            ActivityVisualKind.Notification => "Brush.ActivityNotification",
            ActivityVisualKind.Warning => "Brush.StatusWarning",
            ActivityVisualKind.Error => "Brush.StatusError",
            _ => "Brush.GlassBorder"
        };

        return where.TryFindResource(key) as Brush ?? Brushes.White;
    }

    public static void ApplyAuroraEdge(
        Border? auroraRim,
        ActivityVisualKind kind,
        bool isActive,
        bool animationsEnabled,
        bool reducedMotion,
        AnimationIntensity intensity)
    {
        if (auroraRim is null)
            return;

        var state = States.GetOrCreateValue(auroraRim);
        double targetOpacity = !isActive || kind == ActivityVisualKind.Neutral
            ? 0.0
            : intensity switch
            {
                AnimationIntensity.Subtle => 0.24,
                AnimationIntensity.Expressive => 0.56,
                _ => 0.38
            };

        if (state.LastEdgeKind == kind && Math.Abs(state.LastEdgeOpacity - targetOpacity) < 0.01)
            return;

        state.LastEdgeKind = kind;
        state.LastEdgeOpacity = targetOpacity;
        int token = Interlocked.Increment(ref state.EdgeVersion);

        if (isActive && kind != ActivityVisualKind.Neutral && ResolveActivityBrush(kind, auroraRim) is SolidColorBrush solid)
        {
            var c = solid.Color;
            auroraRim.BorderBrush = new LinearGradientBrush(
                Color.FromArgb(200, c.R, c.G, c.B),
                Color.FromArgb(35, c.R, c.G, c.B),
                new Point(0, 0),
                new Point(0, 1));
        }

        auroraRim.BeginAnimation(UIElement.OpacityProperty, null);

        if (!animationsEnabled || reducedMotion)
        {
            auroraRim.Opacity = targetOpacity;
            return;
        }

        var anim = new DoubleAnimation(auroraRim.Opacity, targetOpacity, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            if (Volatile.Read(ref state.EdgeVersion) != token)
                return;
            auroraRim.BeginAnimation(UIElement.OpacityProperty, null);
            auroraRim.Opacity = targetOpacity;
        };
        auroraRim.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    public static void SetFocusPulse(
        UIElement? indicator,
        bool active,
        bool animationsEnabled,
        bool reducedMotion,
        AnimationIntensity intensity)
    {
        if (indicator is null)
            return;

        var state = States.GetOrCreateValue(indicator);
        bool shouldPulse = active && animationsEnabled && !reducedMotion;

        if (!shouldPulse)
        {
            if (state.IsPulsing)
            {
                Interlocked.Increment(ref state.PulseVersion);
                state.IsPulsing = false;
                indicator.BeginAnimation(UIElement.OpacityProperty, null);
                indicator.Opacity = 1.0;
            }
            return;
        }

        if (state.IsPulsing)
            return;

        state.IsPulsing = true;
        Interlocked.Increment(ref state.PulseVersion);

        double lowOpacity = intensity switch
        {
            AnimationIntensity.Subtle => 0.65,
            AnimationIntensity.Expressive => 0.35,
            _ => 0.48
        };
        int cycleMs = intensity == AnimationIntensity.Expressive ? 1300 : 1750;

        var pulse = new DoubleAnimation(1.0, lowOpacity, TimeSpan.FromMilliseconds(cycleMs / 2.0))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        AmbientFrames.Limit(pulse);
        indicator.BeginAnimation(UIElement.OpacityProperty, pulse);
    }

    public static void AnimateWidthSmooth(
        FrameworkElement bar,
        double fromWidth,
        double toWidth,
        bool animationsEnabled,
        bool reducedMotion,
        AnimationIntensity intensity)
    {
        bar.BeginAnimation(FrameworkElement.WidthProperty, null);
        if (!animationsEnabled || reducedMotion || Math.Abs(toWidth - fromWidth) < 1.0)
        {
            bar.Width = toWidth;
            return;
        }

        int durationMs = intensity switch
        {
            AnimationIntensity.Subtle => 160,
            AnimationIntensity.Expressive => 300,
            _ => 220
        };

        bar.Width = fromWidth;
        var anim = new DoubleAnimation(fromWidth, toWidth, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            bar.BeginAnimation(FrameworkElement.WidthProperty, null);
            bar.Width = toWidth;
        };
        bar.BeginAnimation(FrameworkElement.WidthProperty, anim);
    }

    public static void TriggerCompletionSweep(
        FrameworkElement? element,
        bool animationsEnabled,
        bool reducedMotion,
        AnimationIntensity intensity)
    {
        if (element is null || !animationsEnabled || reducedMotion)
            return;

        var state = States.GetOrCreateValue(element);
        int token = Interlocked.Increment(ref state.SweepVersion);
        int durMs = intensity == AnimationIntensity.Subtle ? 260 : 420;

        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 0.55;
        var sweep = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(durMs))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        sweep.Completed += (_, _) =>
        {
            if (Volatile.Read(ref state.SweepVersion) != token)
                return;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1.0;
        };
        element.BeginAnimation(UIElement.OpacityProperty, sweep);
    }
}
