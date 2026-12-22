using Island.Core.Models;
using Island.Core.Services;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

public class AuroraFeaturesTests
{
    [Fact]
    public void LiveActivityService_StartsPausesResumesAndClears()
    {
        var live = new LiveActivityService();
        Assert.False(live.GetSnapshot().IsActive);

        live.StartPreset(25, "Deep Work");
        var started = live.GetSnapshot();
        Assert.True(started.IsActive);
        Assert.True(started.IsRunning);
        Assert.Equal("Deep Work", started.Label);
        Assert.InRange(started.Remaining.TotalMinutes, 24.5, 25.0);

        live.TogglePauseResume();
        Assert.False(live.GetSnapshot().IsRunning);

        live.TogglePauseResume();
        Assert.True(live.GetSnapshot().IsRunning);

        live.StopAndClear();
        Assert.False(live.GetSnapshot().IsActive);
    }

    [Fact]
    public void IslandStateMachine_SupportsLiveActivityGeometry()
    {
        var settings = new AppSettings { CompactWidth = 176, CompactHeight = 32 };
        var compactIdle = IslandStateMachine.GetTargetGeometry(IslandState.Compact, settings, false, false);
        var compactLive = IslandStateMachine.GetTargetGeometry(IslandState.Compact, settings, false, true);
        var compactBoth = IslandStateMachine.GetTargetGeometry(IslandState.Compact, settings, true, true);
        var expandedLive = IslandStateMachine.GetTargetGeometry(IslandState.LiveActivity, settings, false, true);

        Assert.True(compactLive.Width > compactIdle.Width);
        Assert.True(compactBoth.Width > compactLive.Width);
        Assert.Equal(468, expandedLive.Width);
    }

    [Fact]
    public void AppSettings_NormalizesAndPersistsAuroraProperties()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"aurora_{Guid.NewGuid():N}.json");
        try
        {
            var svc1 = new SettingsService(temp);
            var s = svc1.Current;
            s.Theme = IslandThemeId.PearlLight;
            s.Accent = IslandAccentId.SlateBlue;
            s.ReducedMotion = true;
            s.GamingModeEnabled = false;
            s.Use24HourClock = false;
            s.ShowDateInCompact = false;
            s.Opacity = 0.2; // Clamps to 0.72
            svc1.Update(s);

            var svc2 = new SettingsService(temp);
            Assert.Equal(IslandThemeId.PearlLight, svc2.Current.Theme);
            Assert.Equal(IslandAccentId.SlateBlue, svc2.Current.Accent);
            Assert.True(svc2.Current.ReducedMotion);
            Assert.False(svc2.Current.GamingModeEnabled);
            Assert.False(svc2.Current.Use24HourClock);
            Assert.False(svc2.Current.ShowDateInCompact);
            Assert.Equal(0.72, svc2.Current.Opacity, 3);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    [Fact]
    public void SystemMonitorService_PopulatesRealSparklineHistory()
    {
        using var sys = new SystemMonitorService();
        sys.Sample(includeThermalProbe: false);
        Thread.Sleep(30);
        var snap = sys.Sample(includeThermalProbe: false);

        Assert.Equal(2, snap.CpuHistory.Count);
        Assert.Equal(2, snap.NetworkDownHistory.Count);
    }
}
