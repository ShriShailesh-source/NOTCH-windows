using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Island.Core.Companion;
using Island.Core.Models;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

/// <summary>However long the names are, no text is cut off or drawn outside its box or the island.</summary>
public sealed class TextFitsTests : IDisposable
{
    private const string Long = "A really long name that somebody typed without thinking about how small this window is";
    private readonly string _dir = Directory.CreateTempSubdirectory("island-textfits").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    [Theory]
    [InlineData(true, HomeScreenStyle.Classic)]
    [InlineData(false, HomeScreenStyle.Classic)]
    [InlineData(false, HomeScreenStyle.ColourWash)]
    [InlineData(false, HomeScreenStyle.CoverGlow)]
    [InlineData(false, HomeScreenStyle.RecordDeck)]
    [InlineData(false, HomeScreenStyle.DotMatrix)]
    [InlineData(true, HomeScreenStyle.Titanium)]
    [InlineData(false, HomeScreenStyle.Studio)]
    [InlineData(false, HomeScreenStyle.Stealth)]
    public void NothingSpillsOut_OnAnyPanel(bool use24Hour, HomeScreenStyle style) => IslandRig.Run(_dir, r =>
    {
        r.Win.WindowStartupLocation = WindowStartupLocation.Manual;
        r.Win.ShowActivated = r.Win.ShowInTaskbar = false;
        r.Win.Left = r.Win.Top = -5000;
        r.Win.Show();

        var today = DateOnly.FromDateTime(DateTime.Now);
        r.Calendar.CreateEvent(new CalendarEventDraft(null, Long, Long, today, new TimeOnly(22, 30), new TimeOnly(23, 45), false, Long, 15));
        r.Engine.Companion.AddTask(Long, TaskPriorityLevel.High, today, "A long category name");
        r.Engine.Companion.UpsertNote(null, Long, Long + Long, pinned: true);
        const string folder = @",""cwd"":""C:\\Users\\someone\\a-really-long-project-folder-name-that-goes-on-and-on-and-on""";
        foreach (string agent in new[] { "claude", "codex", "antigravity" })
        {
            r.Send(agent, agent, "UserPromptSubmit", folder + $@",""prompt"":""{Long}""");
            r.Send(agent, agent, "PreToolUse", folder + @",""tool_name"":""Edit"",""tool_input"":{""file_path"":""C:\\x\\AnotherVeryLongFileNameThatGoesOnAndOnForeverAndEver.Designer.cs""}");
        }

        var spills = new List<string>();
        void Look(string where, int wait = 60)
        {
            r.Wait(wait);
            r.Win.UpdateLayout();
            spills.AddRange(Spills(r.Win).Select(s => $"{where}: {s}"));
        }

        Look("pill");
        foreach (var state in new[] { IslandState.ExpandedHub, IslandState.Media, IslandState.Calendar, IslandState.SystemStatus,
            IslandState.FileDrop, IslandState.AgentActivity, IslandState.Intelligence, IslandState.LiveActivity, IslandState.StylePicker })
        {
            r.States.TransitionTo(state);
            Look(state.ToString(), state == IslandState.SystemStatus ? 900 : 60);
            Assert.Equal(state, r.States.CurrentState);
        }
        r.States.TransitionTo(IslandState.DailyCompanion);
        foreach (string tab in new[] { "briefing", "tasks", "notes", "clocks" })
        {
            r.Win.DailyCompanionPanel.SelectTab(tab);
            Look("companion " + tab);
        }
        r.States.TransitionTo(IslandState.ControlCentre);
        foreach (string tab in new[] { "audio", "network", "shortcuts" })
        {
            r.Win.ControlCentrePanel.SelectTab(tab);
            Look("controls " + tab, 500);
        }
        r.States.TransitionTo(IslandState.MiniTools);
        foreach (string tab in new[] { "Calc", "Units", "FX", "QR", "Color" })
        {
            r.Win.MiniToolsPanel.SelectTab(tab);
            Look("tools " + tab);
        }
        r.States.TransitionTo(IslandState.Compact);
        r.Settings.NotificationsEnabled = true;
        r.Queue.Enqueue(new IslandNotification { Title = Long, Subtitle = Long + Long, Kind = NotificationKind.AgentError });
        r.Pump();
        Assert.Equal(IslandState.Notification, r.States.CurrentState);
        Look("alert");

        Assert.True(spills.Count == 0, string.Join("\n", spills.Distinct()));
    }, s => { s.Use24HourClock = use24Hour; s.HomeStyle = style; s.NotificationsEnabled = true; s.AgentNotifyOnStart = false; });

    private static IEnumerable<string> Spills(Island.App.Views.IslandWindow win)
    {
        var host = (FrameworkElement)win.Content;
        Rect Box(FrameworkElement e) => e.TransformToAncestor(host).TransformBounds(new Rect(e.RenderSize));
        var island = Box(win.CapsuleRoot);

        foreach (var text in Tree(host).OfType<TextBlock>().Where(t => t.IsVisible && !string.IsNullOrWhiteSpace(t.Text)))
        {
            string name = $"\"{text.Text[..Math.Min(40, text.Text.Length)]}\" ({text.Name})";
            var box = Box(text);
            if (text.TextWrapping == TextWrapping.NoWrap && text.TextTrimming == TextTrimming.None)
            {
                double needs = new FormattedText(text.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.White, 1).Width;
                if (needs > text.ActualWidth - text.Padding.Left - text.Padding.Right + 1.5)
                    yield return $"{name} is cut off: needs {needs:F0}, has {text.ActualWidth:F0}";
            }

            bool scrolls = false;
            for (var p = VisualTreeHelper.GetParent(text); p is FrameworkElement f && f != host; p = VisualTreeHelper.GetParent(p))
            {
                if (scrolls = f is ScrollContentPresenter)
                    break;
                var edge = f is Border or Button ? Box(f)
                    : LayoutInformation.GetLayoutClip(f) is { } clip ? f.TransformToAncestor(host).TransformBounds(clip.Bounds) : Rect.Empty;
                // Line spacing may reach a little past the letters, above and below
                if (!edge.IsEmpty && edge.Width > 0 && (box.Left < edge.Left - 1 || box.Right > edge.Right + 1 || box.Top < edge.Top - 3 || box.Bottom > edge.Bottom + 3))
                {
                    yield return $"{name} spills out of {f.GetType().Name} {f.Name}: {box} in {edge}";
                    break;
                }
            }
            if (!scrolls && (box.Left < island.Left || box.Right > island.Right || box.Bottom > island.Bottom + 3))
                yield return $"{name} is outside the island";
        }
    }

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var below in Tree(VisualTreeHelper.GetChild(root, i)))
                yield return below;
    }
}
