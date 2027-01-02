using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Island.App.Controls;
using Island.Core.Models;
using Xunit;

namespace Island.Tests;

/// <summary>Trying a look changes nothing for good, and every look leads to every place.</summary>
public sealed class StylePickerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("island-picker").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    [Fact]
    public void PointingTriesALook_LeavingPutsTheOldOneBack() => IslandRig.Run(_dir, r =>
    {
        Open(r);
        Color before = Background(r);
        Point(r, HomeScreenStyle.Studio, Mouse.MouseEnterEvent);
        r.WaitFor(() => Background(r) != before);
        Assert.NotEqual(before, Background(r));
        Assert.Equal(HomeScreenStyle.Classic, r.Win.QaSettings.HomeStyle);
        Assert.Equal(HomeScreenStyle.Classic, r.Win.StylePicker.Selected);

        Point(r, HomeScreenStyle.Studio, Mouse.MouseLeaveEvent);
        r.WaitFor(() => Background(r) == before);
        Assert.Equal(before, Background(r));
    });

    [Fact]
    public void ClosingWhileTrying_PutsTheOldLookBack() => IslandRig.Run(_dir, r =>
    {
        Open(r);
        Color before = Background(r);
        Point(r, HomeScreenStyle.Titanium, Mouse.MouseEnterEvent);
        r.WaitFor(() => Background(r) != before);
        Assert.NotEqual(before, Background(r));
        r.States.TransitionTo(IslandState.Compact);
        r.Wait(400);
        Assert.Equal(before, Background(r));
        Assert.Equal(HomeScreenStyle.Classic, r.Win.QaSettings.HomeStyle);
    });

    [Fact]
    public void PassingOverACard_ChangesNothing() => IslandRig.Run(_dir, r =>
    {
        Open(r);
        Color before = Background(r);
        Point(r, HomeScreenStyle.Studio, Mouse.MouseEnterEvent);
        Point(r, HomeScreenStyle.Studio, Mouse.MouseLeaveEvent);
        r.Wait(400);
        Assert.Equal(before, Background(r));
    });

    [Fact]
    public void ClickingKeepsTheLook_AndShowsTheHomeScreen() => IslandRig.Run(_dir, r =>
    {
        foreach (var style in Enum.GetValues<HomeScreenStyle>().Reverse())
        {
            Open(r);
            Press(r.Win.StylePicker.CardFor(style));
            r.Wait(60);
            Assert.Equal(style, r.Win.QaSettings.HomeStyle);
            Assert.Equal(IslandState.ExpandedHub, r.States.CurrentState);
            Assert.Equal(HomeScene.Has(style), r.Win.HomeSceneView.IsVisible);
            Assert.Equal(style, new Island.Core.Services.SettingsService(Path.Combine(_dir, "settings.json")).Current.HomeStyle);
        }
    });

    [Fact]
    public void ScreenReaderFindsTheCards_ButNotTheButtonsInThePictures() => IslandRig.Run(_dir, r =>
    {
        Open(r);
        foreach (var style in Enum.GetValues<HomeScreenStyle>())
        {
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(r.Win.StylePicker.CardFor(style));
            Assert.Equal(Island.App.Themes.IslandStyle.NameOf(style), peer.GetName());
            Assert.True(peer.GetChildren() is null or { Count: 0 });
        }
    });

    [Theory]
    [InlineData(HomeScreenStyle.Titanium)]
    [InlineData(HomeScreenStyle.Studio)]
    [InlineData(HomeScreenStyle.Stealth)]
    public void EveryButtonIsThere_AndOpensItsPlace(HomeScreenStyle style) => IslandRig.Run(_dir, r =>
    {
        Show(r);
        var places = new Dictionary<HomePart, IslandState>
        {
            [HomePart.Agents] = IslandState.AgentActivity, [HomePart.Media] = IslandState.Media, [HomePart.Calendar] = IslandState.Calendar,
            [HomePart.System] = IslandState.SystemStatus, [HomePart.Focus] = IslandState.LiveActivity, [HomePart.Focus15] = IslandState.LiveActivity,
            [HomePart.Focus25] = IslandState.LiveActivity, [HomePart.Companion] = IslandState.DailyCompanion, [HomePart.Controls] = IslandState.ControlCentre,
            [HomePart.FileDrop] = IslandState.FileDrop, [HomePart.MiniTools] = IslandState.MiniTools
        };
        foreach (var part in Enum.GetValues<HomePart>())
        {
            r.States.TransitionTo(IslandState.ExpandedHub);
            r.Wait(60);
            var button = Buttons(r.Win.HomeSceneView).FirstOrDefault(b => b.IsVisible && (string)b.Tag == part.ToString());
            Assert.True(button is not null, $"{style} has no {part} button");
            string spoken = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(button).GetName();
            Assert.False(string.IsNullOrWhiteSpace(spoken) && button.ToolTip is null, $"{part} has no spoken name");
            Assert.True(button.ActualWidth >= 36 && button.ActualHeight >= 24, $"{part} is too small to hit");
            Press(button);
            r.Pump();
            Assert.Equal(places[part], r.States.CurrentState);
        }
        Assert.Equal(TimeSpan.FromMinutes(25), r.Timer.GetSnapshot().TotalDuration);
    }, s => s.HomeStyle = style);

    [Theory]
    [InlineData("\"ColourWash\"")]
    [InlineData("\"CoverGlow\"")]
    [InlineData("\"SomethingNewer\"")]
    [InlineData("2")]
    [InlineData("null")]
    public void AStyleThatIsGone_BecomesDefault_AndKeepsEveryOtherSetting(string saved)
    {
        string path = Path.Combine(_dir, "old.json");
        File.WriteAllText(path, "{\"SettingsSchemaVersion\": 9, \"HomeStyle\": " + saved + ", \"CompactWidth\": 251, \"PetEnabled\": false, \"OnboardingCompleted\": true}");
        var service = new Island.Core.Services.SettingsService(path);
        Assert.Equal(HomeScreenStyle.Classic, service.Current.HomeStyle);
        Assert.False(service.Current.PetEnabled);
        Assert.Equal(251, service.Current.CompactWidth);
        Assert.False(service.WasFirstRunCreated);
        var next = service.Current.Clone();
        next.HomeStyle = HomeScreenStyle.Stealth;
        service.Update(next);
        Assert.Contains("\"HomeStyle\": \"Stealth\"", File.ReadAllText(path));
        Assert.Equal(HomeScreenStyle.Stealth, new Island.Core.Services.SettingsService(path).Current.HomeStyle);
    }

    private static void Open(IslandRig r)
    {
        Show(r);
        r.States.TransitionTo(IslandState.StylePicker);
        r.Wait(100);
        Assert.True(r.Win.StylePicker.IsVisible);
    }

    private static void Show(IslandRig r)
    {
        if (r.Win.IsVisible)
            return;
        r.Win.WindowStartupLocation = WindowStartupLocation.Manual;
        r.Win.ShowActivated = r.Win.ShowInTaskbar = false;
        r.Win.Left = r.Win.Top = -5000;
        r.Win.Show();
        r.Wait(100);
    }

    private static Color Background(IslandRig r) => ((SolidColorBrush)r.Win.FindResource("Brush.CapsuleBg")).Color;
    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    private static void Point(IslandRig r, HomeScreenStyle style, RoutedEvent how)
        => r.Win.StylePicker.CardFor(style).RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = how });

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button b) yield return b;
            foreach (var below in Buttons(child)) yield return below;
        }
    }
}
