using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Island.App.Themes;
using Island.Core.Models;
using Island.Core.State;
using Xunit;

namespace Island.Tests;

/// <summary>The chosen style dresses the whole island, and nothing but the island.</summary>
public sealed class IslandStyleTests : IDisposable
{
    private static readonly HomeScreenStyle[] Dressed = Enum.GetValues<HomeScreenStyle>().Where(s => s != HomeScreenStyle.Classic).ToArray();
    private readonly string _dir = Directory.CreateTempSubdirectory("island-style").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private static IslandStyle Style(HomeScreenStyle id, IslandThemeId theme = IslandThemeId.ObsidianGlass, Color? cover = null)
        => new(new AppSettings { HomeStyle = id, Theme = theme }, cover);

    [Fact]
    public void Default_AddsNothingToTheColourTheme() => WpfTestHost.Run(() =>
    {
        foreach (var theme in Enum.GetValues<IslandThemeId>())
        {
            var look = Style(HomeScreenStyle.Classic, theme, Colors.Red);
            Assert.Empty(look.Island(1).Keys);
            Assert.Empty(look.Screen(Colors.Red));
            Assert.Null(look.EdgeLight);
        }
    });

    [Fact]
    public void EveryStyle_DefinesTheSameParts() => WpfTestHost.Run(() =>
    {
        string[] needed = ["Brush.Backdrop", "Brush.CapsuleBg", "Brush.SurfaceCard", "Brush.GlassBorder", "Brush.AccentPrimary",
            "Brush.Progress", "Brush.Ring", "Brush.Composer", "Font.Display", "Font.Text", "Radius.Card"];
        foreach (var id in Dressed)
        {
            var island = Style(id).Island(1);
            foreach (string key in needed)
                Assert.True(island.Contains(key), $"{id} has no {key}");
            Assert.NotNull(Style(id).EdgeLight);
        }
    });

    [Fact]
    public void WordsStayReadable_InEveryStyleThemeAndCover() => WpfTestHost.Run(() =>
    {
        var hard = new List<string>();
        foreach (var id in Dressed)
        foreach (var theme in Enum.GetValues<IslandThemeId>())
        foreach (Color cover in new[] { Colors.White, Colors.Black, Colors.Yellow, Colors.Blue, Color.FromRgb(0xC8, 0x40, 0x30) })
        {
            var look = Style(id, theme, cover);
            var p = look.Palette;
            foreach (Color accent in new[] { p.ActivityAgent, p.ActivityDownload, p.ActivitySystem, look.Media })
            {
                var parts = look.Screen(accent);
                // The strongest spot of the background, with a card on top of it
                var ground = Over(Strongest((Brush)parts["Brush.Backdrop"]), Solid(p.CapsuleBackground));
                var card = Over(parts.TryGetValue("Brush.SurfaceCard", out var c) ? Strongest((Brush)c) : p.SecondarySurface, ground);
                foreach (var (name, ink, least) in new[] { ("main", p.PrimaryText, 4.5), ("second", p.SecondaryText, 4.5), ("faint", p.MutedText, 3.0) })
                foreach (var (place, under) in new[] { ("background", ground), ("card", card) })
                    if (Contrast(ink, under) < least)
                        hard.Add($"{id} {theme} cover {cover} accent {accent}: {name} text on {place} {Contrast(ink, under):F1}");
            }
        }
        Assert.True(hard.Count == 0, string.Join("\n", hard.Select(h => h[..h.IndexOf(" accent")] + h[h.IndexOf(':')..]).Distinct().Take(60)));
    });

    [Fact]
    public void Switching_ChangesTheWholeIslandAtOnce_AndOtherWindowsNotAtAll() => IslandRig.Run(_dir, r =>
    {
        Show(r);
        string Seen(FrameworkElement where, string key) => where.FindResource(key) is SolidColorBrush b ? b.Color.ToString() : where.FindResource(key).GetType().Name;
        var screens = new FrameworkElement[] { r.Win.CompactPanel, r.Win.PeekPanel, r.Win.NotificationPanel, r.Win.ExpandedHubPanel, r.Win.MediaPanel, r.Win.CalendarPanel,
            r.Win.SystemPanel, r.Win.LiveActivityPanel, r.Win.AgentActivityPanel, r.Win.IntelligencePanel, r.Win.DailyCompanionPanel, r.Win.ControlCentrePanel, r.Win.MiniToolsPanel, r.Win.FileDropPanel };
        string[] keys = ["Brush.CapsuleBg", "Brush.SurfaceCard", "Brush.AccentPrimary", "Brush.Progress", "Brush.Composer", "Font.Display"];
        string[] Now() => screens.SelectMany(s => keys.Select(k => Seen(s, k))).ToArray();
        string[] Elsewhere() => keys.Select(k => Application.Current.Resources[k] is SolidColorBrush b ? b.Color.ToString() : Application.Current.Resources[k]?.ToString() ?? "").ToArray();

        var normal = Now();
        var others = Elsewhere();
        r.States.TransitionTo(IslandState.SystemStatus);
        r.Wait(300);
        foreach (var style in Dressed)
        {
            var size = (r.Win.CapsuleRoot.Width, r.Win.CapsuleRoot.Height);
            Switch(r, style);
            foreach (var screen in screens)
            {
                Assert.NotSame(Application.Current.Resources["Brush.Backdrop"], screen.FindResource("Brush.Backdrop"));
                Assert.NotEqual(normal.Skip(Array.IndexOf(screens, screen) * keys.Length).Take(keys.Length),
                    keys.Select(k => Seen(screen, k)));
            }
            Assert.NotNull(r.Win.LookBackdrop.Background);
            Assert.Equal(size, (r.Win.CapsuleRoot.Width, r.Win.CapsuleRoot.Height));
            Assert.Equal(IslandState.SystemStatus, r.States.CurrentState);
            Assert.Equal(others, Elsewhere());
        }
        Switch(r, HomeScreenStyle.Classic);
        Assert.Equal(normal, Now());
        Assert.Null(r.Win.LookBackdrop.Background);
    });

    [Fact]
    public void Switching_FadesAndLeavesNothingBehind() => IslandRig.Run(_dir, r =>
    {
        Show(r);
        Switch(r, HomeScreenStyle.DotMatrix);
        Assert.Equal(Visibility.Visible, r.Win.LookFade.Visibility);
        r.WaitFor(() => r.Win.LookFade.Visibility != Visibility.Visible);
        Assert.Equal(Visibility.Collapsed, r.Win.LookFade.Visibility);
        Assert.Null(r.Win.LookFade.Source);
    }, s => s.AnimationsEnabled = true);

    [Fact]
    public void NoStyleKeepsAnythingMovingWhileIdle() => IslandRig.Run(_dir, r =>
    {
        Show(r);
        var moving = (System.Collections.ICollection)typeof(Island.App.Animation.AmbientFrames)
            .GetField("Listeners", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        r.WaitFor(() => moving.Count == 0);
        foreach (var style in Dressed)
        {
            Switch(r, style);
            r.WaitFor(() => moving.Count == 0 && r.Win.LookFade.Source is null);
            Assert.Empty(moving);
            var still = r.Win.LookBackdrop.Background;
            Assert.True(still.IsFrozen, $"{style} has a background that could change");
        }
    }, s => s.AnimationsEnabled = true);

    [Fact]
    public void BoardsKeepTheirMeaning_InEveryStyle() => IslandRig.Run(_dir, r =>
    {
        foreach (var style in Dressed)
        {
            Switch(r, style);
            r.Queue.Enqueue(new IslandNotification { Title = "Time", Kind = NotificationKind.TimerDone });
            r.Pump();
            Assert.Equal("TIME'S UP", r.Board.Trim());
            r.TimeUp();
        }
        Assert.Equal(Color.FromRgb(0x5C, 0xD6, 0x9C), ((SolidColorBrush)Island.App.Controls.SplitFlapBoard.Green).Color);
    });

    private static void Show(IslandRig r)
    {
        r.Win.WindowStartupLocation = WindowStartupLocation.Manual;
        r.Win.ShowActivated = r.Win.ShowInTaskbar = false;
        r.Win.Left = r.Win.Top = -5000;
        r.Win.Show();
        r.Wait(100);
    }

    private static void Switch(IslandRig r, HomeScreenStyle style)
    {
        var next = r.Win.QaSettings.Clone();
        next.HomeStyle = style;
        r.Win.QaApplySettings(next);
        r.Pump();
    }

    private static Color Solid(Color c) => Color.FromRgb(c.R, c.G, c.B);

    private static Color Strongest(Brush brush) => brush switch
    {
        SolidColorBrush s => s.Color,
        GradientBrush g => g.GradientStops.OrderByDescending(s => s.Color.A).ThenByDescending(s => s.Color.R + s.Color.G + s.Color.B).First().Color,
        _ => Colors.Transparent // thin lines and dots, which never fill the space behind a word
    };

    private static Color Over(Color top, Color under)
    {
        double a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
        return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    private static double Contrast(Color a, Color b)
    {
        static double Light(Color c)
        {
            static double Part(byte v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
            return 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        }
        double x = Light(a), y = Light(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
