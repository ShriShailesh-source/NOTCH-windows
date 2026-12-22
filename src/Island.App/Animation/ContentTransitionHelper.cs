using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Island.App.Animation;

/// <summary>
/// Coordinated GPU-composited content choreography with generation-token cancellation,
/// continuous mid-fade retargeting, subtle staggered vertical entry, and smooth text crossfades.
/// </summary>
public static class ContentTransitionHelper
{
    private sealed class TransitionToken
    {
        public int Version;
    }

    private static readonly ConditionalWeakTable<FrameworkElement, TransitionToken> Tokens = new();

    private static int NextVersion(FrameworkElement panel)
    {
        var token = Tokens.GetOrCreateValue(panel);
        return Interlocked.Increment(ref token.Version);
    }

    private static int CurrentVersion(FrameworkElement panel)
        => Tokens.TryGetValue(panel, out var token) ? Volatile.Read(ref token.Version) : 0;

    public static void RevealPanel(FrameworkElement panel, bool animationsEnabled, bool reducedMotion, double speedMultiplier, int revealDelayMs = 0)
    {
        int expectedVersion = NextVersion(panel);
        panel.BeginAnimation(UIElement.OpacityProperty, null);

        double speed = Math.Clamp(speedMultiplier, 0.5, 2.0);
        bool wasVisible = panel.Visibility == Visibility.Visible;
        panel.Visibility = Visibility.Visible;

        if (!animationsEnabled)
        {
            ResetStaggeredChildren(panel);
            panel.Opacity = 1.0;
            panel.RenderTransform = Transform.Identity;
            return;
        }

        double startOpacity = (wasVisible && !double.IsNaN(panel.Opacity) && panel.Opacity > 0.02 && panel.Opacity < 0.99)
            ? panel.Opacity
            : 0.0;

        int baseDurationMs = reducedMotion ? 150 : 225;
        int effectiveDelayMs = startOpacity > 0.05 ? 0 : Math.Max(0, reducedMotion ? Math.Min(revealDelayMs, 30) : revealDelayMs);
        var delay = TimeSpan.FromMilliseconds(effectiveDelayMs / speed);
        var duration = TimeSpan.FromMilliseconds(baseDurationMs / speed);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        panel.Opacity = startOpacity;
        var fadeAnim = new DoubleAnimation(startOpacity, 1.0, duration)
        {
            BeginTime = delay,
            EasingFunction = ease
        };
        fadeAnim.Completed += (_, _) =>
        {
            if (CurrentVersion(panel) != expectedVersion)
                return;
            panel.BeginAnimation(UIElement.OpacityProperty, null);
            panel.Opacity = 1.0;
        };
        panel.BeginAnimation(UIElement.OpacityProperty, fadeAnim);

        if (reducedMotion)
        {
            ResetStaggeredChildren(panel);
            panel.RenderTransform = Transform.Identity;
            return;
        }

        // Subtle vertical settle (zero horizontal scale so columns stay strictly aligned)
        var translate = new TranslateTransform(0, 5);
        panel.RenderTransform = translate;
        var yAnim = new DoubleAnimation(5, 0, duration)
        {
            BeginTime = delay,
            EasingFunction = ease
        };
        translate.BeginAnimation(TranslateTransform.YProperty, yAnim);

        StaggerLogicalRows(panel, speed, ease, effectiveDelayMs);
    }

    public static void DismissPanel(FrameworkElement panel, bool animationsEnabled, bool reducedMotion, double speedMultiplier, int dismissDurationMs = 70)
    {
        int expectedVersion = NextVersion(panel);
        if (panel.Visibility != Visibility.Visible)
        {
            panel.BeginAnimation(UIElement.OpacityProperty, null);
            panel.Opacity = 1.0;
            return;
        }

        panel.BeginAnimation(UIElement.OpacityProperty, null);

        if (!animationsEnabled)
        {
            panel.Visibility = Visibility.Collapsed;
            panel.Opacity = 1.0;
            ResetStaggeredChildren(panel);
            return;
        }

        double speed = Math.Clamp(speedMultiplier, 0.5, 2.0);
        int dur = Math.Clamp(reducedMotion ? Math.Min(dismissDurationMs, 65) : dismissDurationMs, 40, 140);
        var duration = TimeSpan.FromMilliseconds(dur / speed);
        var fadeOut = new DoubleAnimation(panel.Opacity, 0, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            if (CurrentVersion(panel) != expectedVersion)
                return;

            panel.BeginAnimation(UIElement.OpacityProperty, null);
            panel.Visibility = Visibility.Collapsed;
            panel.Opacity = 1.0;
            ResetStaggeredChildren(panel);
        };
        panel.BeginAnimation(UIElement.OpacityProperty, fadeOut);
    }

    /// <summary>
    /// Gentle transition when switching text/month/track data in-place without popping.
    /// </summary>
    public static void CrossfadeElement(FrameworkElement element, bool animationsEnabled, bool reducedMotion, double speedMultiplier)
    {
        if (!animationsEnabled)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1.0;
            element.RenderTransform = Transform.Identity;
            return;
        }

        int expectedVersion = NextVersion(element);
        double speed = Math.Clamp(speedMultiplier, 0.5, 2.0);
        var duration = TimeSpan.FromMilliseconds((reducedMotion ? 110 : 150) / speed);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 0.15;
        var fade = new DoubleAnimation(0.15, 1.0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (CurrentVersion(element) != expectedVersion)
                return;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = 1.0;
        };
        element.BeginAnimation(UIElement.OpacityProperty, fade);

        if (!reducedMotion)
        {
            var slide = new TranslateTransform(0, 3);
            element.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(3, 0, duration) { EasingFunction = ease });
        }
    }

    private static void StaggerLogicalRows(FrameworkElement panel, double speed, IEasingFunction ease, int baseDelayMs)
    {
        // Expect outer panel Grid with one inner Margin Grid containing vertical rows (Hub/Media/Calendar/System/Agents)
        if (panel is not Grid outerGrid || outerGrid.Children.Count == 0)
            return;

        if (outerGrid.Children[0] is not Grid contentGrid || contentGrid.Children.Count <= 1)
            return;

        int stepIndex = 0;
        foreach (UIElement child in contentGrid.Children)
        {
            if (child is not FrameworkElement fe)
                continue;

            int rowStagger = Math.Min(stepIndex * 18, 48);
            int totalDelayMs = baseDelayMs + rowStagger;
            stepIndex++;

            if (rowStagger == 0)
            {
                NextVersion(fe);
                fe.BeginAnimation(UIElement.OpacityProperty, null);
                fe.Opacity = 1.0;
                fe.RenderTransform = Transform.Identity;
                continue;
            }

            int token = NextVersion(fe);
            fe.BeginAnimation(UIElement.OpacityProperty, null);
            fe.Opacity = 0.0;

            var itemFade = new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150 / speed))
            {
                BeginTime = TimeSpan.FromMilliseconds(totalDelayMs / speed),
                EasingFunction = ease
            };
            itemFade.Completed += (_, _) =>
            {
                if (CurrentVersion(fe) != token)
                    return;
                fe.BeginAnimation(UIElement.OpacityProperty, null);
                fe.Opacity = 1.0;
            };
            fe.BeginAnimation(UIElement.OpacityProperty, itemFade);

            var slide = new TranslateTransform(0, 4);
            fe.RenderTransform = slide;
            var itemSlide = new DoubleAnimation(4, 0, TimeSpan.FromMilliseconds(160 / speed))
            {
                BeginTime = TimeSpan.FromMilliseconds(totalDelayMs / speed),
                EasingFunction = ease
            };
            slide.BeginAnimation(TranslateTransform.YProperty, itemSlide);
        }
    }

    private static void ResetStaggeredChildren(FrameworkElement panel)
    {
        if (panel is not Grid outerGrid || outerGrid.Children.Count == 0)
            return;
        if (outerGrid.Children[0] is not Grid contentGrid)
            return;

        foreach (UIElement child in contentGrid.Children)
        {
            if (child is FrameworkElement fe)
            {
                NextVersion(fe);
                fe.BeginAnimation(UIElement.OpacityProperty, null);
                fe.Opacity = 1.0;
                fe.RenderTransform = Transform.Identity;
            }
        }
    }
}
