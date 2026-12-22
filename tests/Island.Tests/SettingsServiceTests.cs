using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class SettingsServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _settingsPath;

    public SettingsServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "IslandTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _settingsPath = Path.Combine(_tempDir, "settings.json");
    }

    [Fact]
    public void Load_CreatesNormalizedDefaults_WhenFileMissing()
    {
        var svc = new SettingsService(_settingsPath);
        Assert.True(File.Exists(_settingsPath));
        Assert.Equal(IslandThemeId.ObsidianGlass, svc.Current.Theme);
        Assert.Equal(IslandPositionAnchor.TopCenter, svc.Current.PositionAnchor);
    }

    [Fact]
    public void Update_PersistsChangesAcrossInstances_AndClampsOutOfRangeValues()
    {
        var svc1 = new SettingsService(_settingsPath);
        var modified = svc1.Current;
        modified.Theme = IslandThemeId.DuskRose;
        modified.CompactWidth = 9999; // Should clamp to 380
        modified.Opacity = 0.1;       // Should clamp to 0.55
        modified.MediaIntegrationEnabled = false;
        modified.SelectedMonitorDeviceName = @"\\.\DISPLAY2";

        svc1.Update(modified);

        var svc2 = new SettingsService(_settingsPath);
        Assert.Equal(IslandThemeId.DuskRose, svc2.Current.Theme);
        Assert.Equal(360, svc2.Current.CompactWidth);
        Assert.Equal(0.72, svc2.Current.Opacity, 3);
        Assert.False(svc2.Current.MediaIntegrationEnabled);
        Assert.Equal(@"\\.\DISPLAY2", svc2.Current.SelectedMonitorDeviceName);
    }

    [Fact]
    public void ResetToDefaults_RestoresFactorySettings()
    {
        var svc = new SettingsService(_settingsPath);
        var modified = svc.Current;
        modified.Theme = IslandThemeId.CharcoalMinimal;
        modified.AnimationsEnabled = false;
        svc.Update(modified);

        var reset = svc.ResetToDefaults();
        Assert.Equal(IslandThemeId.ObsidianGlass, reset.Theme);
        Assert.True(reset.AnimationsEnabled);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }
}
