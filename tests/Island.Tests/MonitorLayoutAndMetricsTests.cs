using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class MonitorLayoutAndMetricsTests
{
    [Fact]
    public void CalculateIslandPositionDip_CentersCorrectlyOn150PercentScaledDisplay()
    {
        // 2560x1600 physical screen @ 150% scale => 1706.67 x 1066.67 DIP
        var monitor = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY1",
            FriendlyName: "Display 1",
            BoundsPx: new PixelRect(0, 0, 2560, 1600),
            WorkAreaPx: new PixelRect(0, 0, 2560, 1528),
            ScaleFactor: 1.5,
            IsPrimary: true);

        var (leftDip, topDip) = MonitorLayoutCalculator.CalculateIslandPositionDip(
            monitor,
            windowWidthDip: 200,
            IslandPositionAnchor.TopCenter,
            topMarginPx: 15,
            horizontalOffsetPx: 0);

        double expectedCenterLeft = (2560.0 / 1.5 - 200.0) / 2.0;
        Assert.Equal(expectedCenterLeft, leftDip, 2);
        Assert.Equal(10.0, topDip, 2);
    }

    [Fact]
    public void CalculateIslandPositionDip_HandlesSecondaryMonitorOffset()
    {
        var secondary = new DisplayMonitorInfo(
            DeviceName: @"\\.\DISPLAY2",
            FriendlyName: "Display 2",
            BoundsPx: new PixelRect(2560, 0, 4480, 1080),
            WorkAreaPx: new PixelRect(2560, 0, 4480, 1040),
            ScaleFactor: 1.0,
            IsPrimary: false);

        var (leftDip, _) = MonitorLayoutCalculator.CalculateIslandPositionDip(
            secondary,
            windowWidthDip: 200,
            IslandPositionAnchor.TopCenter,
            topMarginPx: 10,
            horizontalOffsetPx: 0);

        // 2560 + (1920 - 200) / 2 = 3420
        Assert.Equal(3420.0, leftDip, 2);
    }

    [Fact]
    public void MetricsFormatter_FormatsBytesBandwidthAndTime()
    {
        Assert.Equal("16.0 GB", MetricsFormatter.FormatBytesToGb(16UL * 1024 * 1024 * 1024));
        Assert.Equal("512 B/s", MetricsFormatter.FormatBandwidth(512));
        Assert.Equal("2.5 KB/s", MetricsFormatter.FormatBandwidth(2560));
        Assert.Equal("1.50 MB/s", MetricsFormatter.FormatBandwidth(1.5 * 1024 * 1024));
        Assert.Equal("3:05", MetricsFormatter.FormatTimeSpan(TimeSpan.FromSeconds(185)));
    }

    [Fact]
    public void SystemMonitorService_ReturnsRealMemoryAndCpuBounds()
    {
        using var sys = new SystemMonitorService();
        Thread.Sleep(50);
        var snap = sys.Sample(includeThermalProbe: false);

        Assert.True(snap.RamTotalBytes > 0);
        Assert.InRange(snap.RamPercent, 0, 100);
        Assert.InRange(snap.CpuPercent, 0, 100);
    }
}
