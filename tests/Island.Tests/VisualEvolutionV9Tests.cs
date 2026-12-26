using System.Windows;
using System.Windows.Controls;
using Island.App.Animation;
using Island.App.Themes;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public sealed class VisualEvolutionV9Tests
{
    private static void RunOnStaThread(Action action)
        => WpfTestHost.Run(action);

    [Theory]
    [InlineData(60, 70, 1)]
    [InlineData(120, 70, 2)]
    [InlineData(165, 70, 2)]
    [InlineData(60, 35, 2)]
    public void AmbientFrames_SkipsWholeScreenFramesOnFastScreens(double screenHz, double target, int expected)
        => Assert.Equal(expected, Island.App.Animation.AmbientFrames.FramesPerDraw(1000.0 / screenHz, target));

    [Fact]
    public void ThemePalette_ResolvesSystemThemeSemanticTokensAndRadiusScale()
    {
        var resolved = ThemePalette.ResolveEffectiveTheme(IslandThemeId.System);
        Assert.True(resolved is IslandThemeId.ObsidianGlass or IslandThemeId.PearlLight);

        var palette = ThemePalette.ForTheme(IslandThemeId.ObsidianGlass, IslandAccentId.IceBlue, 0.94);
        // Default Ice Blue + Muted Violet secondary + activity-aware palette
        Assert.Equal(System.Windows.Media.Color.FromRgb(124, 196, 255), palette.AccentPrimary);
        Assert.Equal(System.Windows.Media.Color.FromRgb(157, 132, 246), palette.AccentSecondary);
        Assert.Equal(palette.ActivityDownload, palette.AccentPrimary);
        Assert.Equal(palette.ActivityAgent, palette.AccentSecondary);

        RunOnStaThread(() =>
        {
            palette.ApplyToResourceDictionary(Application.Current.Resources, cornerRadiusScale: 1.2);
            var cardRadius = Assert.IsType<CornerRadius>(Application.Current.Resources["Radius.Card"]);
            Assert.Equal(16.8, cardRadius.TopLeft, precision: 1);
            Assert.NotNull(Application.Current.Resources["Brush.ActivityDownload"]);
            Assert.NotNull(Application.Current.Resources["Brush.ActivityAgent"]);
            Assert.NotNull(Application.Current.Resources["Brush.ActivitySystem"]);
            Assert.NotNull(Application.Current.Resources["Brush.AuroraEdge"]);
            Assert.NotNull(Application.Current.Resources["Brush.StatusSuccess"]);
            Assert.NotNull(Application.Current.Resources["Brush.StatusWarning"]);
            Assert.NotNull(Application.Current.Resources["Brush.StatusError"]);
        });
    }

    [Fact]
    public void AppSettings_AppearanceV9SettingsPersistAndRestoreCleanly()
    {
        var path = Path.Combine(Path.GetTempPath(), $"island_v9_set_{Guid.NewGuid():N}.json");
        try
        {
            var svc = new SettingsService(path);
            var updated = svc.Current.Clone();
            updated.Theme = IslandThemeId.System;
            updated.Accent = IslandAccentId.Violet;
            updated.AnimationIntensity = AnimationIntensity.Expressive;
            updated.CompactStyle = CompactAppearanceStyle.Minimal;
            updated.CornerRadiusScale = 1.15;
            updated.Opacity = 0.86;
            updated.ReducedMotion = true;
            svc.Update(updated);

            var reloaded = new SettingsService(path).Current;
            Assert.Equal(IslandThemeId.System, reloaded.Theme);
            Assert.Equal(IslandAccentId.Violet, reloaded.Accent);
            Assert.Equal(AnimationIntensity.Expressive, reloaded.AnimationIntensity);
            Assert.Equal(CompactAppearanceStyle.Minimal, reloaded.CompactStyle);
            Assert.Equal(1.15, reloaded.CornerRadiusScale, precision: 2);
            Assert.Equal(0.86, reloaded.Opacity, precision: 2);
            Assert.True(reloaded.ReducedMotion);

            // Geometry scales expanded CornerRadius cleanly
            var geomScaled = IslandStateMachine.GetTargetGeometry(IslandState.ExpandedHub, reloaded, false);
            var geomDefault = IslandStateMachine.GetTargetGeometry(IslandState.ExpandedHub, AppSettings.Default, false);
            Assert.Equal(30.0, geomDefault.CornerRadius);
            Assert.Equal(34.5, geomScaled.CornerRadius, precision: 1);

            var reset = svc.ResetToDefaults();
            Assert.Equal(IslandAccentId.Silver, reset.Accent);
            Assert.Equal(AnimationIntensity.Balanced, reset.AnimationIntensity);
            Assert.Equal(CompactAppearanceStyle.Ambient, reset.CompactStyle);
            Assert.Equal(1.0, reset.CornerRadiusScale);
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public void SignatureEffectsAndSpringAnimator_HonorIntensityAndStopCleanlyAtIdle()
    {
        RunOnStaThread(() =>
        {
            var snapCount = 0;
            using var anim = new SpringAnimator(
                new SpringStateSnapshot(184, 32, 16, 1.0, 1.0, 0.45),
                _ => snapCount++);

            anim.Intensity = AnimationIntensity.Subtle;
            anim.AnimateTo(new SpringStateSnapshot(484, 282, 30, 1.0, 1.0, 1.0), MotionProfile.Expansion);
            for (int i = 0; i < 60 && anim.IsAnimating; i++)
                anim.StepPhysics(0.016);
            Assert.False(anim.IsAnimating);
            Assert.InRange(anim.CurrentSnapshot.Width, 483.0, 485.0);
            Assert.True(snapCount > 2);

            // Aurora Edge & Focus Pulse activate cleanly and clear to zero idle overhead
            var rim = new Border { Opacity = 0 };
            SignatureMotionEffects.ApplyAuroraEdge(rim, ActivityVisualKind.Download, isActive: true, animationsEnabled: false, reducedMotion: false, AnimationIntensity.Balanced);
            Assert.True(rim.Opacity > 0.2);

            SignatureMotionEffects.ApplyAuroraEdge(rim, ActivityVisualKind.Neutral, isActive: false, animationsEnabled: false, reducedMotion: false, AnimationIntensity.Balanced);
            Assert.Equal(0.0, rim.Opacity);

            var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6 };
            SignatureMotionEffects.SetFocusPulse(dot, active: true, animationsEnabled: true, reducedMotion: false, AnimationIntensity.Balanced);
            SignatureMotionEffects.SetFocusPulse(dot, active: false, animationsEnabled: true, reducedMotion: false, AnimationIntensity.Balanced);
            Assert.Equal(1.0, dot.Opacity);
        });
    }
}
