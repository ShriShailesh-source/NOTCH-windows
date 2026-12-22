using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class VisibilityAndNonInterferenceTests
{
    [Fact]
    public void VisibilityPolicy_DefaultsToBackgroundWhenInactiveInAutomaticMode()
    {
        var settings = AppSettings.Default;
        Assert.Equal(IslandVisibilityMode.Automatic, settings.VisibilityMode);

        // Inactive Compact -> stays in Background (behind Chrome / VS Code / Explorer)
        Assert.Equal(
            IslandWindowLayer.Background,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.Compact, isSessionPinned: false, isHoverActive: false, isInteractiveSession: false, isFullscreenBlocked: false));

        // Deliberate hover -> InteractiveOverlay
        Assert.Equal(
            IslandWindowLayer.InteractiveOverlay,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.Compact, isSessionPinned: false, isHoverActive: true, isInteractiveSession: false, isFullscreenBlocked: false));

        // Expanded state or interactive session -> InteractiveOverlay
        Assert.Equal(
            IslandWindowLayer.InteractiveOverlay,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.ExpandedHub, isSessionPinned: false, isHoverActive: false, isInteractiveSession: true, isFullscreenBlocked: false));

        // Manual Pin -> InteractiveOverlay even when Compact
        Assert.Equal(
            IslandWindowLayer.InteractiveOverlay,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.Compact, isSessionPinned: true, isHoverActive: false, isInteractiveSession: false, isFullscreenBlocked: false));

        // Fullscreen / game blocks even when Pinned
        Assert.Equal(
            IslandWindowLayer.FullscreenHidden,
            VisibilityPolicyService.EvaluateWindowLayer(settings, IslandState.Compact, isSessionPinned: true, isHoverActive: true, isInteractiveSession: false, isFullscreenBlocked: true));
    }

    [Theory]
    [InlineData(1.0, IslandPositionAnchor.TopCenter)]
    [InlineData(1.25, IslandPositionAnchor.TopCenter)]
    [InlineData(1.5, IslandPositionAnchor.TopLeft)]
    [InlineData(1.25, IslandPositionAnchor.TopRight)]
    public void HoverActivationRect_AlignsWithMonitorTopAndRespectsTabClearance(double scale, IslandPositionAnchor anchor)
    {
        var mon = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            FriendlyName: "Primary",
            BoundsPx: new PixelRect(0, 0, 1920, 1200),
            WorkAreaPx: new PixelRect(0, 0, 1920, 1140),
            ScaleFactor: scale,
            IsPrimary: true);

        var settings = new AppSettings
        {
            PositionAnchor = anchor,
            HoverZoneWidthPx = 180,
            HoverZoneHeightPx = 10
        };

        var zone = VisibilityPolicyService.CalculateHoverActivationRectPx(mon, settings);
        Assert.Equal(0, zone.Top);
        int expectedBottom = (int)Math.Round((Math.Min(settings.TopMarginPx, 16) + Math.Max(settings.HoverZoneHeightPx, 14)) * scale);
        Assert.Equal(expectedBottom, zone.Bottom);

        int centerX = (zone.Left + zone.Right) / 2;
        // Top-edge dwell and upper capsule hover both hit cleanly
        Assert.True(VisibilityPolicyService.ContainsPoint(zone, centerX, 2));
        Assert.True(VisibilityPolicyService.ContainsPoint(zone, centerX, (int)Math.Round(15 * scale)));
        // Lower Chrome address bar (y = 50 DIPs) does NOT fall inside trigger strip
        Assert.False(VisibilityPolicyService.ContainsPoint(zone, centerX, (int)Math.Round(50 * scale)));
    }

    [Fact]
    public void FullscreenDetector_DistinguishesMaximizedChromeFromFullscreenYouTubeAndGames()
    {
        var monitor = new PixelRect(0, 0, 1920, 1200);

        // Maximized Chrome with visible taskbar (Bottom == 1140 < 1200) -> NOT fullscreen!
        var maximizedChrome = new PixelRect(-8, -8, 1928, 1140);
        Assert.False(FullscreenDetectorService.EvaluateForegroundWindowCoversMonitor(maximizedChrome, monitor, "Chrome_WidgetWin_1", 0x15C70000));

        // Maximized Chrome with Auto-Hide Taskbar (bounds -9,-9,1929,1209 and WS_MAXIMIZE | WS_THICKFRAME style 0x15C70000) -> NOT fullscreen!
        var autoHideMaxChrome = new PixelRect(-9, -9, 1929, 1209);
        Assert.False(FullscreenDetectorService.EvaluateForegroundWindowCoversMonitor(autoHideMaxChrome, monitor, "Chrome_WidgetWin_1", 0x15C70000));

        // Maximized VS Code -> NOT fullscreen!
        var maximizedVsCode = new PixelRect(0, 0, 1920, 1140);
        Assert.False(FullscreenDetectorService.EvaluateForegroundWindowCoversMonitor(maximizedVsCode, monitor, "Chrome_WidgetWin_1", 0x15C70000));

        // Fullscreen YouTube in Chrome (F11 / Video Fullscreen) or Borderless Game -> strips thickframe & flush monitor edges -> TRUE!
        var fullscreenYoutube = new PixelRect(0, 0, 1920, 1200);
        Assert.True(FullscreenDetectorService.EvaluateForegroundWindowCoversMonitor(fullscreenYoutube, monitor, "Chrome_WidgetWin_1", 0x16000000));

        // Desktop shell (Progman / WorkerW / Shell_TrayWnd) covers monitor but must NEVER count as fullscreen!
        Assert.False(FullscreenDetectorService.EvaluateForegroundWindowCoversMonitor(fullscreenYoutube, monitor, "Progman"));
        Assert.False(FullscreenDetectorService.EvaluateForegroundWindowCoversMonitor(fullscreenYoutube, monitor, "WorkerW"));
    }

    [Fact]
    public void SettingsService_PersistsAndClampsVisibilityAndHoverSettings()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"vis_set_{Guid.NewGuid():N}.json");
        try
        {
            var svc1 = new SettingsService(temp);
            var s = svc1.Current;
            s.VisibilityMode = IslandVisibilityMode.HiddenUntilInvoked;
            s.IsPinned = true;
            s.PersistPinState = false;
            s.HoverActivationEnabled = false;
            s.HoverSensitivity = HoverSensitivity.High;
            s.HoverCollapseDelayMs = 9999; // clamps to 1500
            s.HoverZoneWidthPx = 40;       // clamps to 100
            s.HoverZoneHeightPx = 99;      // clamps to 24
            s.PositionPreset = IslandPositionPreset.BelowTabs;
            s.HideInFullscreen = false;
            s.HideInGames = true;
            s.RestoreAfterFullscreen = false;
            s.ClickToExpandEnabled = false;
            svc1.Update(s);

            var svc2 = new SettingsService(temp);
            Assert.Equal(IslandVisibilityMode.HiddenUntilInvoked, svc2.Current.VisibilityMode);
            Assert.True(svc2.Current.IsPinned);
            Assert.False(svc2.Current.PersistPinState);
            Assert.False(svc2.Current.HoverActivationEnabled);
            Assert.Equal(HoverSensitivity.High, svc2.Current.HoverSensitivity);
            Assert.Equal(1500, svc2.Current.HoverCollapseDelayMs);
            Assert.Equal(100, svc2.Current.HoverZoneWidthPx);
            Assert.Equal(24, svc2.Current.HoverZoneHeightPx);
            Assert.Equal(IslandPositionPreset.BelowTabs, svc2.Current.PositionPreset);
            Assert.False(svc2.Current.HideInFullscreen);
            Assert.True(svc2.Current.HideInGames);
            Assert.False(svc2.Current.RestoreAfterFullscreen);
            Assert.False(svc2.Current.ClickToExpandEnabled);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
