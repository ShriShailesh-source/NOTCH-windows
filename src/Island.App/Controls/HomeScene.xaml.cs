using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Island.Core.Models;

namespace Island.App.Controls;

/// <summary>What the home screen has to say at this moment. Only real values go in here.</summary>
public sealed record HomeFacts(string Clock, DateTime Now)
{
    public string Agents { get; init; } = "Idle";
    public int AgentCount { get; init; }
    public string Media { get; init; } = "No playback";
    public string Calendar { get; init; } = "Nothing planned";
    public string System { get; init; } = "CPU and memory";
    /// <summary>The time left on a running focus timer, or nothing when none runs.</summary>
    public string? Focus { get; init; }
    public double FocusLeft { get; init; }
    public bool AgentsOn { get; init; } = true;
    public bool MediaOn { get; init; } = true;
    public bool CalendarOn { get; init; } = true;
    public bool SystemOn { get; init; } = true;
}

/// <summary>A place the home screen leads to, or a timer it starts.</summary>
public enum HomePart { Agents, Media, Calendar, System, Focus, Focus15, Focus25, Companion, Controls, FileDrop, MiniTools }

/// <summary>The home screens of Titanium, Studio and Stealth: three arrangements of the same buttons.</summary>
public partial class HomeScene : UserControl
{
    private const int Ticks = 40;
    private int _litTicks = -1;

    public event Action<HomePart>? Pressed;

    public HomeScene()
    {
        InitializeComponent();
        DialOff.Data = Dial(0, Ticks);
        // A screen reader says the name of each place, as it is written on the button
        foreach (var (name, buttons) in new[] { ("Agents", new[] { TiAgents, StuAgents, SteAgents }), ("Media", [TiMedia, StuMedia, SteMedia]), ("Calendar", [TiCalendar, StuCalendar, SteCalendar]), ("System", [TiSystem, StuSystem, SteSystem]) })
            foreach (var button in buttons)
                System.Windows.Automation.AutomationProperties.SetName(button, name);
    }

    public static bool Has(HomeScreenStyle style) => style is HomeScreenStyle.Titanium or HomeScreenStyle.Studio or HomeScreenStyle.Stealth;

    private void OnPartClicked(object sender, RoutedEventArgs e)
    {
        if (Enum.TryParse<HomePart>((sender as FrameworkElement)?.Tag as string, out var part))
            Pressed?.Invoke(part);
    }

    public void Show(HomeScreenStyle style, HomeFacts facts)
    {
        TitaniumRoot.Visibility = style == HomeScreenStyle.Titanium ? Visibility.Visible : Visibility.Collapsed;
        StudioRoot.Visibility = style == HomeScreenStyle.Studio ? Visibility.Visible : Visibility.Collapsed;
        StealthRoot.Visibility = style == HomeScreenStyle.Stealth ? Visibility.Visible : Visibility.Collapsed;

        TiAgentsSays.Text = StuAgentsSays.Text = SteAgentsSays.Text = facts.Agents;
        TiMediaSays.Text = StuMediaSays.Text = SteMediaSays.Text = facts.Media;
        TiCalendarSays.Text = StuCalendarSays.Text = SteCalendarSays.Text = facts.Calendar;
        TiSystemSays.Text = StuSystemSays.Text = SteSystemSays.Text = facts.System;
        foreach (var button in new[] { TiAgents, StuAgents, SteAgents }) button.IsEnabled = facts.AgentsOn;
        foreach (var button in new[] { TiMedia, StuMedia, SteMedia }) button.IsEnabled = facts.MediaOn;
        foreach (var button in new[] { TiCalendar, StuCalendar, SteCalendar }) button.IsEnabled = facts.CalendarOn;
        foreach (var button in new[] { TiSystem, StuSystem, SteSystem }) button.IsEnabled = facts.SystemOn;

        // The dial counts the timer down, and tells the time when none runs
        DialLabel.Text = facts.Focus is null ? facts.Now.ToString("ddd d MMM") : "Focus";
        DialText.Text = facts.Focus ?? facts.Clock;
        int lit = (int)Math.Ceiling(Ticks * (facts.Focus is null ? facts.Now.Minute / 60.0 : Math.Clamp(facts.FocusLeft, 0, 1)));
        if (lit != _litTicks)
        {
            _litTicks = lit;
            DialOn.Data = Dial(0, lit);
        }

        LcdTime.Text = facts.Clock;
        LcdDate.Text = facts.Now.ToString("dddd d MMMM").ToUpperInvariant();
        StuFocusText.Text = facts.Focus ?? "Ready";
        KnobTurn.Angle = facts.Focus is null ? -135 : -135 + 270 * Math.Clamp(facts.FocusLeft, 0, 1);

        SteFocusText.Text = facts.Focus is null ? "Focus timer" : $"Focus · {facts.Focus}";
        bool busy = facts.AgentCount > 0;
        SteCount.Text = facts.AgentCount > 9 ? "9+" : facts.AgentCount.ToString();
        SteCount.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SteStar.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
    }

    // Lines around the edge of the watch face, starting at the top
    private static Geometry Dial(int from, int to)
    {
        var lines = new StreamGeometry();
        using (var pen = lines.Open())
        {
            for (int i = from; i < to; i++)
            {
                double angle = (i * 360.0 / Ticks - 90) * Math.PI / 180;
                var way = new Vector(Math.Cos(angle), Math.Sin(angle));
                pen.BeginFigure(new Point(70, 70) + way * (i % 5 == 0 ? 53 : 56), false, false);
                pen.LineTo(new Point(70, 70) + way * 62, true, false);
            }
        }
        lines.Freeze();
        return lines;
    }
}
