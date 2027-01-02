using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Island.App.Themes;
using Island.Core.Models;

namespace Island.App.Controls;

/// <summary>Every look side by side, each drawn in its own colours. Point at one to try it, click to keep it.</summary>
public sealed class StylePickerView : UniformGrid
{
    private sealed record Card(Button Button, Border Ring, TextBlock Name, Path Tick, ContentControl Picture, HomeScene? Scene);

    private readonly Dictionary<HomeScreenStyle, Card> _cards = new();
    private readonly DispatcherTimer _rest = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private HomeScreenStyle? _pointedAt;
    private HomeScreenStyle? _tried;
    private object? _drawnWith;
    private readonly TextBlock _dotClock = new() { FontSize = 78, FontWeight = FontWeights.Bold, LineHeight = 78, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };

    /// <summary>The pointer has rested on a look; nothing when it has left them all.</summary>
    public event Action<HomeScreenStyle?>? Trying;
    public event Action<HomeScreenStyle>? Chosen;

    public StylePickerView()
    {
        Columns = 4;
        foreach (var style in Enum.GetValues<HomeScreenStyle>())
            Children.Add((_cards[style] = MakeCard(style)).Button);

        // Passing over a card on the way to another one changes nothing
        _rest.Tick += (_, _) =>
        {
            _rest.Stop();
            if (_tried == _pointedAt)
                return;
            _tried = _pointedAt;
            Trying?.Invoke(_tried);
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                return;
            _rest.Stop();
            _pointedAt = _tried = null;
        };
    }

    public HomeScreenStyle Selected { get; private set; }
    internal Button CardFor(HomeScreenStyle style) => _cards[style].Button;

    public void Show(AppSettings settings, HomeScreenStyle selected, Color? cover, HomeFacts facts)
    {
        Selected = selected;
        _dotClock.Text = facts.Clock;
        foreach (var (style, card) in _cards)
        {
            bool on = style == selected;
            card.Tick.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            card.Ring.BorderThickness = new Thickness(on ? 2 : 1);
            card.Ring.SetResourceReference(Border.BorderBrushProperty, on ? "Brush.AccentPrimary" : "Brush.GlassBorder");
            card.Name.SetResourceReference(TextBlock.ForegroundProperty, on ? "Brush.TextPrimary" : "Brush.TextSecondary");
            card.Scene?.Show(style, facts);
        }

        // The pictures only change with the colour theme or the song
        object wanted = (ThemePalette.ResolveEffectiveTheme(settings.Theme), settings.Accent, settings.Opacity, cover);
        if (wanted.Equals(_drawnWith))
            return;
        _drawnWith = wanted;
        foreach (var (style, card) in _cards)
        {
            var dressed = settings.Clone();
            dressed.HomeStyle = style;
            card.Picture.Content = Picture(new IslandStyle(dressed, cover), card.Scene);
        }
    }

    private Card MakeCard(HomeScreenStyle style)
    {
        var picture = new ContentControl { Focusable = false, IsHitTestVisible = false };
        KeyboardNavigation.SetTabNavigation(picture, KeyboardNavigationMode.None);
        KeyboardNavigation.SetDirectionalNavigation(picture, KeyboardNavigationMode.None);
        var ring = new Border { CornerRadius = new CornerRadius(13), IsHitTestVisible = false };
        var tick = new Path
        {
            Data = Geometry.Parse("M1,5 L4,8 L10,1"), StrokeThickness = 1.8, Width = 10, Height = 8, Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed
        };
        tick.SetResourceReference(Shape.StrokeProperty, "Brush.AccentPrimary");
        var name = new TextBlock { Text = IslandStyle.NameOf(style), FontSize = 12, FontWeight = FontWeights.SemiBold };
        name.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Text");

        var frame = new Grid { Height = 78, Background = Brushes.Transparent };
        frame.Children.Add(new Viewbox { Child = picture, Margin = new Thickness(5) });
        frame.Children.Add(ring);
        var all = new StackPanel { Background = Brushes.Transparent, Children =
        {
            frame,
            new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0),
                Children = { tick, name }
            }
        } };

        var template = new ControlTemplate(typeof(Button)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
        var button = new CardButton { Content = all, Template = template, Cursor = Cursors.Hand, Focusable = false, Margin = new Thickness(4, 0, 4, 10) };
        System.Windows.Automation.AutomationProperties.SetName(button, name.Text);
        button.MouseEnter += (_, _) =>
        {
            if (style != Selected)
                ring.SetResourceReference(Border.BorderBrushProperty, "Brush.TextSecondary");
            PointAt(style);
        };
        button.MouseLeave += (_, _) =>
        {
            if (style != Selected)
                ring.SetResourceReference(Border.BorderBrushProperty, "Brush.GlassBorder");
            PointAt(null);
        };
        button.Click += (_, _) =>
        {
            _rest.Stop();
            _pointedAt = _tried = null;
            Chosen?.Invoke(style);
        };
        return new Card(button, ring, name, tick, picture, HomeScene.Has(style) ? new HomeScene() : null);
    }

    // The buttons inside a picture are only drawn: neither Tab nor a screen reader should find them
    private sealed class CardButton : Button
    {
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Peer(this);
        private sealed class Peer(Button owner) : System.Windows.Automation.Peers.ButtonAutomationPeer(owner)
        {
            protected override List<System.Windows.Automation.Peers.AutomationPeer>? GetChildrenCore() => null;
        }
    }

    private void PointAt(HomeScreenStyle? style)
    {
        _pointedAt = style;
        _rest.Stop();
        _rest.Start();
    }

    // The island at its real size, which the card then shrinks
    private FrameworkElement Picture(IslandStyle look, HomeScene? scene)
    {
        var inside = new Canvas { Width = 416, Height = 292 };
        void Put(FrameworkElement part, double x, double y, double width, double height)
        {
            part.Width = width;
            part.Height = height;
            Canvas.SetLeft(part, x);
            Canvas.SetTop(part, y);
            inside.Children.Add(part);
        }
        Border Block(string brush, double corner = 16)
        {
            var block = new Border { CornerRadius = new CornerRadius(corner), BorderThickness = new Thickness(1) };
            block.SetResourceReference(Border.BackgroundProperty, brush);
            block.SetResourceReference(Border.BorderBrushProperty, "Brush.GlassBorder");
            return block;
        }

        if (scene is not null)
        {
            (scene.Parent as Panel)?.Children.Remove(scene);
            Put(Block("Brush.TextPrimary", 5), 18, 20, 96, 10);
            for (int i = 0; i < 5; i++)
                Put(Block("Brush.ControlHover", 13), 246 + i * 32, 13, 26, 26);
            Put(scene, 14, 48, 388, 232);
        }
        else
        {
            var p = look.Palette;
            Color[] colours = [p.ActivityAgent, look.Media, p.ActivityDownload, p.ActivitySystem];
            if (look.Id == HomeScreenStyle.DotMatrix)
            {
                (_dotClock.Parent as Panel)?.Children.Remove(_dotClock);
                _dotClock.SetResourceReference(TextBlock.FontFamilyProperty, "Font.Display");
                _dotClock.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextPrimary");
                Put(_dotClock, 16, 16, 300, 84);
            }
            else
            {
                Put(Block("Brush.TextPrimary", 5), 18, 20, 96, 10);
                for (int i = 0; i < 5; i++)
                    Put(Block("Brush.ControlHover", 13), 246 + i * 32, 13, 26, 26);
            }
            if (look.Id == HomeScreenStyle.RecordDeck)
            {
                foreach (var (size, fill) in new[] { (212.0, Color.FromRgb(0x05, 0x05, 0x06)), (170.0, Color.FromRgb(0x1A, 0x1A, 0x1E)), (164.0, Color.FromRgb(0x05, 0x05, 0x06)), (86.0, Color.FromRgb(0xF0, 0x80, 0x6A)), (12.0, Color.FromRgb(0x0A, 0x0B, 0x0F)) })
                    Put(new Ellipse { Fill = new SolidColorBrush(fill) }, 106 - size / 2 - 40, 162 - size / 2, size, size);
                for (int i = 0; i < 4; i++)
                    Put(Block("Brush.ElevatedCard", 9), 190, 66 + i * 50, 208, 38);
            }
            else
            {
                double top = look.Id == HomeScreenStyle.DotMatrix ? 112 : 48;
                double tall = look.Id == HomeScreenStyle.DotMatrix ? 54 : 62;
                for (int i = 0; i < 4; i++)
                {
                    var tile = Block("Brush.SurfaceCard");
                    if (look.Id == HomeScreenStyle.ColourWash)
                        tile.Background = (Brush)look.Screen(colours[i])["Brush.SurfaceCard"];
                    double x = 14 + i % 2 * 198, y = top + i / 2 * (tall + 8);
                    Put(tile, x, y, 190, tall);
                    Put(new Ellipse { Fill = new SolidColorBrush(colours[i]) }, x + 14, y + tall / 2 - 13, 26, 26);
                }
                if (look.Id != HomeScreenStyle.DotMatrix)
                    Put(Block("Brush.SurfaceCard"), 14, 186, 388, 38);
                for (int i = 0; i < 4; i++)
                    Put(Block("Brush.SurfaceCard"), 14 + i * 99, 232, 91, 46);
            }
        }

        var back = new Border { CornerRadius = new CornerRadius(34) };
        back.SetResourceReference(Border.BackgroundProperty, "Brush.Backdrop");
        var island = new Border
        {
            CornerRadius = new CornerRadius(34), BorderThickness = new Thickness(1),
            Child = new Grid { Children = { back, inside } },
            Clip = new RectangleGeometry(new Rect(0, 0, 418, 294), 34, 34)
        };
        island.Resources.MergedDictionaries.Add(look.Whole());
        island.SetResourceReference(Border.BackgroundProperty, "Brush.CapsuleBg");
        island.SetResourceReference(Border.BorderBrushProperty, "Brush.GlassBorder");
        return island;
    }
}
