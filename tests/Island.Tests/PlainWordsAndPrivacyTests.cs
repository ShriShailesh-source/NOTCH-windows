using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.Utilities;
using Xunit;

namespace Island.Tests;

public class PlainWordsAndPrivacyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-plain-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void ClockFormat_FollowsThe24HourSetting()
    {
        var afternoon = new TimeOnly(14, 5, 9);
        try
        {
            ClockFormat.Use24Hour = true;
            Assert.Equal("14:05", ClockFormat.Short(afternoon));
            Assert.Equal("14:05:09", ClockFormat.Long(afternoon));
            ClockFormat.Use24Hour = false;
            Assert.Equal("2:05 PM", ClockFormat.Short(afternoon));
            Assert.Equal("2:05:09 PM", ClockFormat.Long(afternoon));
            // A world clock must keep its own time, not change to this PC's zone
            Assert.Equal("2:05 PM", ClockFormat.Short(new DateTimeOffset(2026, 1, 2, 14, 5, 0, TimeSpan.FromHours(9))));
            Assert.Equal(string.Empty, ClockFormat.Short(null));
        }
        finally
        {
            ClockFormat.Use24Hour = true;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AgentHistory_IsOnlySavedWhileTheSwitchIsOn(bool enabled)
    {
        var history = new AgentHistoryService(Path.Combine(_dir, "history.json"));
        var router = new AgentEventRouter(history) { HistoryEnabled = enabled };

        var ev = router.Ingest(new RawAgentBridgeEnvelope
        {
            Source = "claude",
            HookEvent = "PreToolUse",
            PayloadJson = """{"session_id":"s1","cwd":"C:\\Code\\Demo","tool_name":"Bash","tool_input":{"command":"dotnet test"}}"""
        }, new AppSettings());

        Assert.NotNull(ev);
        Assert.NotEmpty(router.GetSessionsSnapshot()); // live status works either way
        Assert.Equal(enabled, history.Query().Count > 0);
        Assert.Equal(enabled, history.QueryTimeline().Count > 0);
        Assert.Equal(enabled, File.Exists(history.HistoryFilePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExistingUsers_KeepTheirHistoryChoice(bool saved)
    {
        string path = Path.Combine(_dir, "existing.json");
        var first = new SettingsService(path);
        var settings = first.Current;
        settings.DesktopMemoryEnabled = saved;
        first.Update(settings);

        Assert.Equal(saved, new SettingsService(path).Current.DesktopMemoryEnabled);
    }

    [Fact]
    public void AgentSettingsWithoutIsland_AreNotConnected_NotBroken()
    {
        string path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, """{"theme":"dark"}""");

        var (found, valid, message) = new AgentHookInstallerService().ValidateHookConfig(AgentKind.ClaudeCode, path);

        Assert.False(found);
        Assert.False(valid);
        Assert.Contains("Click Connect", message);
    }
}
