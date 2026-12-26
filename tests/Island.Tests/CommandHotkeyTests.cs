using Island.Core.Models;
using Island.Core.Services;
using Xunit;

namespace Island.Tests;

public class CommandHotkeyTests
{
    [Fact]
    public void EveryChoiceInSettings_IsARealShortcutOrOff()
    {
        Assert.Contains(new AppSettings().CommandCentreHotkey, CommandHotkey.Choices);
        foreach (var choice in CommandHotkey.Choices)
            Assert.True(CommandHotkey.IsOff(choice) || CommandHotkey.TryParse(choice, out _, out _), choice);
        Assert.False(CommandHotkey.TryParse("Ctrl+Banana", out _, out _));
    }

    [Fact]
    public void TakenShortcut_IsReportedOncePerShortcut()
    {
        var settings = new AppSettings();
        Assert.True(CommandHotkey.ShouldWarn("Ctrl+Alt+Space", settings.HotkeyWarningShownFor));

        settings.HotkeyWarningShownFor = "Ctrl+Alt+Space";
        var saved = settings.Clone();
        Assert.False(CommandHotkey.ShouldWarn("Ctrl+Alt+Space", saved.HotkeyWarningShownFor));
        Assert.True(CommandHotkey.ShouldWarn("Ctrl+Alt+I", saved.HotkeyWarningShownFor));
    }
}
