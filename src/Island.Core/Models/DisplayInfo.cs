namespace Island.Core.Models;

public sealed record PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public sealed record DisplayMonitorInfo(
    string DeviceName,
    string FriendlyName,
    PixelRect BoundsPx,
    PixelRect WorkAreaPx,
    double ScaleFactor,
    bool IsPrimary)
{
    public string DisplayLabel => IsPrimary
        ? $"{FriendlyName} ({BoundsPx.Width}x{BoundsPx.Height} @ {ScaleFactor:P0}) [Primary]"
        : $"{FriendlyName} ({BoundsPx.Width}x{BoundsPx.Height} @ {ScaleFactor:P0})";
}

public static class MonitorLayoutCalculator
{
    public static (double LeftDip, double TopDip) CalculateIslandPositionDip(
        DisplayMonitorInfo monitor,
        double windowWidthDip,
        IslandPositionAnchor anchor,
        int topMarginPx,
        int horizontalOffsetPx)
    {
        double scale = monitor.ScaleFactor > 0.25 ? monitor.ScaleFactor : 1.0;

        double monLeftDip = monitor.BoundsPx.Left / scale;
        double monTopDip = monitor.BoundsPx.Top / scale;
        double monWidthDip = monitor.BoundsPx.Width / scale;

        double topDip = monTopDip + (topMarginPx / scale);
        double offsetDip = horizontalOffsetPx / scale;

        double leftDip = anchor switch
        {
            IslandPositionAnchor.TopLeft => monLeftDip + 24.0 + offsetDip,
            IslandPositionAnchor.TopRight => monLeftDip + monWidthDip - windowWidthDip - 24.0 + offsetDip,
            _ => monLeftDip + (monWidthDip - windowWidthDip) / 2.0 + offsetDip
        };

        // Clamp within monitor bounds with small safety margin
        double minLeft = monLeftDip + 4.0;
        double maxLeft = monLeftDip + Math.Max(4.0, monWidthDip - windowWidthDip - 4.0);
        leftDip = Math.Clamp(leftDip, minLeft, maxLeft);

        return (leftDip, topDip);
    }
}
