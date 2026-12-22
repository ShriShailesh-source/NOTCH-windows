using Island.Core.Models;

namespace Island.Core.Services;

/// <summary>
/// Pure policy evaluator for intelligent visibility layers, hover activation geometry,
/// sensitivity dwell thresholds, and non-interfering z-order decisions.
/// </summary>
public static class VisibilityPolicyService
{
    public static int GetActivationDwellMs(HoverSensitivity sensitivity) => sensitivity switch
    {
        HoverSensitivity.High => 120,
        HoverSensitivity.Low => 360,
        _ => 220
    };

    public static int GetDefaultTopMarginForPreset(IslandPositionPreset preset, int currentCustomMargin) => preset switch
    {
        IslandPositionPreset.TopEdge => 2,
        IslandPositionPreset.Standard => 10,
        IslandPositionPreset.BelowTabs => 44,
        _ => Math.Clamp(currentCustomMargin, 0, 120)
    };

    public static IslandWindowLayer EvaluateWindowLayer(
        AppSettings settings,
        IslandState currentState,
        bool isSessionPinned,
        bool isHoverActive,
        bool isInteractiveSession,
        bool isFullscreenBlocked,
        bool hasAutoRevealActivity = false)
    {
        if (isFullscreenBlocked)
            return IslandWindowLayer.FullscreenHidden;

        bool isPinnedEffective = isSessionPinned || settings.VisibilityMode == IslandVisibilityMode.AlwaysVisible;
        if (isPinnedEffective)
            return IslandWindowLayer.InteractiveOverlay;

        if (currentState != IslandState.Compact || isHoverActive || isInteractiveSession || hasAutoRevealActivity)
            return IslandWindowLayer.InteractiveOverlay;

        return IslandWindowLayer.Background;
    }

    /// <summary>
    /// Computes the deliberate hover trigger zone in physical screen coordinates aligned with the island anchor.
    /// Anchored to the top screen edge band so backgrounded capsules behind Chrome/VS Code remain reachable
    /// without obstructing tab clicks lower down unless the pointer dwells in the trigger strip.
    /// </summary>
    public static PixelRect CalculateHoverActivationRectPx(
        DisplayMonitorInfo monitor,
        AppSettings settings)
    {
        double scale = monitor.ScaleFactor > 0.25 ? monitor.ScaleFactor : 1.0;
        int zoneWidthPx = (int)Math.Round(settings.HoverZoneWidthPx * scale);
        int effectiveDepthDip = Math.Min(settings.TopMarginPx, 16) + Math.Max(settings.HoverZoneHeightPx, 14);
        int zoneHeightPx = Math.Max(12, (int)Math.Round(effectiveDepthDip * scale));

        int marginLeftPx = (int)Math.Round(24.0 * scale);
        int offsetPx = settings.HorizontalOffsetPx;

        int leftPx = settings.PositionAnchor switch
        {
            IslandPositionAnchor.TopLeft => monitor.BoundsPx.Left + marginLeftPx + offsetPx,
            IslandPositionAnchor.TopRight => monitor.BoundsPx.Right - marginLeftPx - zoneWidthPx + offsetPx,
            _ => monitor.BoundsPx.Left + ((monitor.BoundsPx.Width - zoneWidthPx) / 2) + offsetPx
        };

        int minLeft = monitor.BoundsPx.Left;
        int maxLeft = monitor.BoundsPx.Right - zoneWidthPx;
        leftPx = Math.Clamp(leftPx, minLeft, Math.Max(minLeft, maxLeft));

        // Fitts's Law top-edge anchor extending cleanly into the upper capsule band.
        int topPx = monitor.BoundsPx.Top;
        return new PixelRect(leftPx, topPx, leftPx + zoneWidthPx, topPx + zoneHeightPx);
    }

    public static bool ContainsPoint(PixelRect rect, int x, int y)
        => x >= rect.Left && x <= rect.Right && y >= rect.Top && y <= rect.Bottom;
}
