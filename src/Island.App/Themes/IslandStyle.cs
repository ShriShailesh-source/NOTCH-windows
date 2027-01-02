using System.Windows;
using System.Windows.Media;
using Island.Core.Models;

namespace Island.App.Themes;

/// <summary>
/// The one definition of each look: background, accent, fonts, borders, bars, boards and pet.
/// Every screen reads it through resources, so a look is never set by hand in one place only.
/// Default adds nothing of its own, which keeps it exactly as the colour theme draws it.
/// </summary>
public sealed class IslandStyle
{
    private static readonly FontFamily Inter = new(new Uri("pack://application:,,,/"), "/ISLAND;component/Fonts/#Inter, Segoe UI, Arial");
    private static readonly FontFamily Dots = new(new Uri("pack://application:,,,/"), "/ISLAND;component/Fonts/#Doto, /ISLAND;component/Fonts/#Inter, Segoe UI, Arial");
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Segoe UI");
    private static readonly Color Coral = Color.FromRgb(0xF0, 0x80, 0x6A);
    private static readonly Color Red = Color.FromRgb(0xFF, 0x4D, 0x4D);
    private static readonly Color NoCover = Color.FromRgb(0x8C, 0x6C, 0xE0);

    public HomeScreenStyle Id { get; }
    public ThemePalette Palette { get; }
    public FontFamily HeadingFont { get; } = Inter;
    public FontFamily TextFont { get; } = Inter;

    /// <summary>The song's colour, or a violet when nothing has a cover.</summary>
    public Color Cover { get; }

    public Color Pet { get; } = Color.FromRgb(0xF5, 0xF7, 0xFA);
    /// <summary>The song's own colour for music everywhere, the same key in every look.</summary>
    public Color Media { get; } = Color.FromRgb(0xF2, 0x78, 0x9F);

    /// <summary>The two colours of the light on the edge of an open panel; none keeps its usual blue and violet.</summary>
    public (Color Near, Color Far)? EdgeLight { get; }

    public Color BoardTop { get; } = Color.FromRgb(0x2B, 0x2D, 0x34);
    public Color BoardBottom { get; } = Color.FromRgb(0x22, 0x24, 0x2A);
    public Color BoardInk { get; } = Colors.White;
    /// <summary>Plain letters in every look: a board is read at a glance, and dots are too thin that small.</summary>
    public FontFamily BoardFont { get; } = new("Cascadia Mono, Consolas");

    /// <summary>The music screen wears the look itself, instead of the moving lines in the song's colour.</summary>
    public bool PaintsMusicItself => Id is HomeScreenStyle.ColourWash or HomeScreenStyle.RecordDeck or HomeScreenStyle.DotMatrix;

    /// <summary>The weather card keeps the look's own colours instead of the sky's.</summary>
    public bool HasOwnSky => Id is HomeScreenStyle.RecordDeck or HomeScreenStyle.DotMatrix;

    public bool IsDefault => Id == HomeScreenStyle.Classic;

    public IslandStyle(AppSettings settings, Color? cover)
    {
        Id = settings.HomeStyle;
        bool light = ThemePalette.ResolveEffectiveTheme(settings.Theme) == IslandThemeId.PearlLight;
        Cover = Readable(cover ?? NoCover, light);
        var theme = ThemePalette.ForTheme(settings.Theme, settings.Accent, settings.Opacity);
        byte glass = theme.CapsuleBackground.A;

        switch (Id)
        {
            case HomeScreenStyle.ColourWash:
                EdgeLight = (theme.ActivityDownload, theme.ActivityAgent);
                Pet = Mix(Colors.White, theme.ActivityAgent, 0.22);
                BoardTop = Color.FromRgb(0x4A, 0x44, 0x6E);
                BoardBottom = Color.FromRgb(0x3E, 0x39, 0x5E);
                break;

            case HomeScreenStyle.CoverGlow:
                // Frosted cards, so the light behind shows through them
                var frost = light ? Colors.Black : Colors.White;
                var glow = light ? Mix(Cover, Colors.Black, 0.45) : Mix(Cover, Colors.White, 0.4);
                theme = theme with
                {
                    SecondarySurface = Alpha(0x12, frost),
                    SurfaceSubtle = Alpha(0x0C, frost),
                    ElevatedCard = Alpha(0x22, frost),
                    GlassHighlightBorder = Alpha(0x24, frost),
                    AccentPrimary = glow,
                    AccentSecondary = Mix(glow, frost, 0.35),
                    AccentForeground = light ? Colors.White : Color.FromRgb(0x0C, 0x0D, 0x10),
                    AuroraEdge = Alpha(0x87, glow)
                };
                EdgeLight = (glow, Cover);
                Pet = Mix(Colors.White, Cover, 0.25);
                BoardTop = Mix(Color.FromRgb(0x2B, 0x2D, 0x34), Cover, 0.22);
                BoardBottom = Mix(Color.FromRgb(0x22, 0x24, 0x2A), Cover, 0.18);
                break;

            case HomeScreenStyle.RecordDeck:
                // Warm black and sleeve-note cream, in every colour theme
                var cream = Color.FromRgb(0xF0, 0xD8, 0xC0);
                theme = Dark(theme, settings) with
                {
                    CapsuleBackground = Color.FromArgb(glass, 0x11, 0x0E, 0x0D),
                    DialogBackground = Color.FromArgb(252, 0x14, 0x10, 0x0F),
                    SecondarySurface = Color.FromRgb(0x1D, 0x18, 0x16),
                    SurfaceSubtle = Color.FromRgb(0x17, 0x13, 0x12),
                    ElevatedCard = Color.FromRgb(0x2B, 0x24, 0x20),
                    GlassHighlightBorder = Alpha(0x26, cream),
                    PrimaryText = Color.FromRgb(0xF8, 0xF1, 0xE7),
                    SecondaryText = Color.FromRgb(0xD3, 0xC7, 0xB9),
                    MutedText = Color.FromRgb(0xA8, 0x9B, 0x8D),
                    AccentPrimary = Coral,
                    AccentSecondary = Color.FromRgb(0xE8, 0xC3, 0x9A),
                    AccentForeground = Color.FromRgb(0x1A, 0x0E, 0x0A),
                    AuroraEdge = Alpha(0x87, Coral),
                    ActivityAgent = Color.FromRgb(0xE8, 0xC3, 0x9A),
                    ActivityDownload = Coral,
                    ActivitySystem = Color.FromRgb(0xB5, 0xC7, 0x9A),
                    ActivityNotification = cream,
                    SubtleControlFill = Alpha(0x1C, cream),
                    SubtleControlHover = Alpha(0x34, cream),
                    ProgressTrack = Alpha(0x2C, cream)
                };
                Media = Coral;
                EdgeLight = (Color.FromRgb(0xE8, 0xC3, 0x9A), Coral);
                Pet = Color.FromRgb(0xF6, 0xE9, 0xD8);
                BoardTop = Color.FromRgb(0x35, 0x2C, 0x27);
                BoardBottom = Color.FromRgb(0x2A, 0x23, 0x1F);
                BoardInk = Color.FromRgb(0xF8, 0xF1, 0xE7);
                break;

            case HomeScreenStyle.DotMatrix:
                // White dots on black with one red light, in every colour theme
                theme = Dark(theme, settings) with
                {
                    CapsuleBackground = Color.FromArgb(glass, 0x08, 0x09, 0x0B),
                    DialogBackground = Color.FromArgb(252, 0x0A, 0x0B, 0x0E),
                    SecondarySurface = Color.FromRgb(0x0A, 0x0B, 0x0F),
                    SurfaceSubtle = Color.FromRgb(0x0A, 0x0B, 0x0F),
                    ElevatedCard = Color.FromRgb(0x1C, 0x1E, 0x24),
                    GlassHighlightBorder = Alpha(0x38, Colors.White),
                    PrimaryText = Color.FromRgb(0xF6, 0xF7, 0xF9),
                    SecondaryText = Color.FromRgb(0xC9, 0xCF, 0xDA),
                    MutedText = Color.FromRgb(0xB4, 0xBC, 0xCB),
                    AccentPrimary = Colors.White,
                    AccentSecondary = Red,
                    AccentForeground = Color.FromRgb(0x0A, 0x0B, 0x0F),
                    AuroraEdge = Alpha(0x87, Colors.White),
                    ActivityDownload = Colors.White,
                    ActivityAgent = Colors.White,
                    ActivitySystem = Colors.White,
                    SubtleControlFill = Alpha(0x1A, Colors.White),
                    SubtleControlHover = Alpha(0x34, Colors.White),
                    ProgressTrack = Alpha(0x1E, Colors.White)
                };
                Media = Red;
                EdgeLight = (Colors.White, Red);
                HeadingFont = Dots;
                TextFont = Mono;
                BoardTop = Color.FromRgb(0x24, 0x26, 0x2C);
                BoardBottom = Color.FromRgb(0x1C, 0x1E, 0x23);
                break;
        }
        Palette = theme;
    }

    /// <summary>The look for the whole island. Other windows keep the colour theme. Default adds nothing.</summary>
    public ResourceDictionary Island(double cornerRadiusScale)
    {
        var resources = new ResourceDictionary();
        if (IsDefault)
            return resources;
        Palette.ApplyToResourceDictionary(resources, cornerRadiusScale);
        resources["Font.Display"] = HeadingFont;
        resources["Font.Text"] = TextFont;
        resources["Brush.ActivityMedia"] = Solid(Media);
        if (Id == HomeScreenStyle.DotMatrix)
        {
            resources["Radius.Card"] = new CornerRadius(12);
            resources["Radius.Control"] = new CornerRadius(8);
        }
        foreach (var (key, value) in Screen(Id == HomeScreenStyle.ColourWash ? Palette.ActivityAgent : Palette.AccentPrimary))
            resources[key] = value;
        return resources;
    }

    /// <summary>
    /// What changes from screen to screen: each has its own accent, and the look decides what it colours.
    /// </summary>
    public Dictionary<string, object> Screen(Color accent)
    {
        if (IsDefault)
            return new();
        var frost = Palette.PrimaryText;
        var parts = new Dictionary<string, object>
        {
            ["Brush.Composer"] = Across(Alpha(0x1C, frost), Alpha(0x0A, frost), new Point(0, 0), new Point(1, 1)),
            ["Brush.Ring"] = Solid(Id switch
            {
                HomeScreenStyle.CoverGlow or HomeScreenStyle.RecordDeck => Palette.AccentPrimary,
                HomeScreenStyle.DotMatrix => Red,
                _ => Palette.ActivitySystem
            })
        };
        switch (Id)
        {
            case HomeScreenStyle.ColourWash:
                parts["Brush.Backdrop"] = Across(Alpha(0x4C, accent), Alpha(0, accent), new Point(0, 0), new Point(0.95, 0.8));
                parts["Brush.Composer"] = Across(Alpha(0x38, accent), Alpha(0x0C, accent), new Point(0, 0), new Point(1, 1));
                parts["Brush.SurfaceCard"] = Wash(accent, 0x38);
                parts["Brush.ElevatedCard"] = Wash(accent, 0x58);
                parts["Brush.GlassBorder"] = Solid(Alpha(0x4A, accent));
                parts["Brush.AccentPrimary"] = Solid(accent);
                parts["Brush.Progress"] = Across(accent, Mix(accent, Colors.White, 0.45), new Point(0, 0), new Point(1, 0));
                break;

            case HomeScreenStyle.CoverGlow:
                parts["Brush.Backdrop"] = Light();
                parts["Brush.Progress"] = Across(Cover, Palette.AccentPrimary, new Point(0, 0), new Point(1, 0));
                break;

            case HomeScreenStyle.RecordDeck:
                parts["Brush.Backdrop"] = Grooves();
                parts["Brush.Progress"] = Solid(Coral);
                parts["Mask.Ring"] = GroovedRing();
                break;

            case HomeScreenStyle.DotMatrix:
                parts["Brush.Backdrop"] = DotGrid();
                parts["Brush.Composer"] = Solid(Palette.SecondarySurface);
                parts["Brush.Progress"] = Blocks(Red);
                parts["Mask.Ring"] = DottedRing();
                break;
        }
        foreach (var part in parts.Values)
            (part as Freezable)?.Freeze();
        return parts;
    }

    /// <summary>A tint from the left that settles into the normal card colour.</summary>
    private Brush Wash(Color accent, byte strength)
    {
        var card = Palette.SecondarySurface;
        var brush = Across(Mix(card, accent, strength / 255.0), card, new Point(0, 0), new Point(1, 0.35));
        brush.GradientStops[1].Offset = 0.85;
        return brush;
    }

    // A white cover would swallow white words, and a black one dark words, so its light is held back
    private static Color Readable(Color cover, bool light)
    {
        static double Light(Color c) => 0.2126 * Math.Pow(c.R / 255.0, 2.2) + 0.7152 * Math.Pow(c.G / 255.0, 2.2) + 0.0722 * Math.Pow(c.B / 255.0, 2.2);
        for (int i = 0; i < 40 && (light ? Light(cover) < 0.45 : Light(cover) > 0.19); i++)
            cover = Mix(cover, light ? Colors.White : Colors.Black, 0.06);
        return cover;
    }

    private static ThemePalette Dark(ThemePalette theme, AppSettings settings)
        => ThemePalette.ResolveEffectiveTheme(settings.Theme) == IslandThemeId.PearlLight
            ? ThemePalette.ForTheme(IslandThemeId.ObsidianGlass, settings.Accent, settings.Opacity)
            : theme;

    // The cover's light, hanging from the top edge
    private Brush Light()
    {
        var light = new RadialGradientBrush { Center = new Point(0.5, 0.05), GradientOrigin = new Point(0.5, 0.05), RadiusX = 0.72, RadiusY = 0.95 };
        light.GradientStops.Add(new GradientStop(Alpha(0x78, Cover), 0));
        light.GradientStops.Add(new GradientStop(Alpha(0x38, Cover), 0.55));
        light.GradientStops.Add(new GradientStop(Alpha(0, Cover), 1));
        return light;
    }

    // The edge of a big record lying behind everything, lit from one side
    private static Brush Grooves()
    {
        var drawing = new DrawingGroup();
        var centre = new Point(504, 0);
        drawing.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 504, 468))));
        for (int i = 0; i < 46; i++)
            drawing.Children.Add(new GeometryDrawing(null, new Pen(Solid(Alpha((byte)(i % 3 == 0 ? 0x16 : 0x09), Color.FromRgb(0xF0, 0xD8, 0xC0))), 1),
                new EllipseGeometry(centre, 60 + i * 9, 60 + i * 9)));
        drawing.ClipGeometry = new RectangleGeometry(new Rect(0, 0, 504, 468));
        return new DrawingBrush(drawing)
        {
            Stretch = Stretch.None, AlignmentX = AlignmentX.Right, AlignmentY = AlignmentY.Top,
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 504, 468)
        };
    }

    private static Brush DotGrid() => new DrawingBrush(
        new GeometryDrawing(Solid(Alpha(0x14, Colors.White)), null, new EllipseGeometry(new Point(5, 5), 1, 1)))
    {
        TileMode = TileMode.Tile,
        Viewport = new Rect(0, 0, 10, 10), ViewportUnits = BrushMappingMode.Absolute,
        Viewbox = new Rect(0, 0, 10, 10), ViewboxUnits = BrushMappingMode.Absolute
    };

    private static Brush Blocks(Color colour) => new DrawingBrush(
        new GeometryDrawing(Solid(colour), null, new RectangleGeometry(new Rect(0, 0, 5.5, 20))))
    {
        TileMode = TileMode.Tile,
        Viewport = new Rect(0, 0, 8, 20), ViewportUnits = BrushMappingMode.Absolute,
        Viewbox = new Rect(0, 0, 8, 20), ViewboxUnits = BrushMappingMode.Absolute
    };

    // Masks for the round meters, 100 wide with the band along the edge
    private static Brush DottedRing()
    {
        const int dots = 48;
        var ring = new GeometryGroup();
        for (int i = 0; i < dots; i++)
        {
            double angle = (i + 0.5) * Math.Tau / dots;
            ring.Children.Add(new EllipseGeometry(new Point(50 + 46.8 * Math.Cos(angle), 50 + 46.8 * Math.Sin(angle)), 2.1, 2.1));
        }
        return RingMask(new GeometryDrawing(Brushes.White, null, ring));
    }

    private static Brush GroovedRing()
    {
        var lines = new DrawingGroup();
        foreach (double radius in new[] { 44.3, 46.8, 49.3 })
            lines.Children.Add(new GeometryDrawing(null, new Pen(Brushes.White, 1.5), new EllipseGeometry(new Point(50, 50), radius, radius)));
        return RingMask(lines);
    }

    private static Brush RingMask(Drawing drawing) => new DrawingBrush(drawing)
    {
        ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 100, 100), Stretch = Stretch.Fill
    };

    private static LinearGradientBrush Across(Color from, Color to, Point start, Point end) => new(from, to, start, end);

    private static SolidColorBrush Solid(Color colour) => new(colour);

    private static Color Alpha(byte alpha, Color colour) => Color.FromArgb(alpha, colour.R, colour.G, colour.B);

    private static Color Mix(Color from, Color to, double amount)
    {
        byte Part(byte a, byte b) => (byte)Math.Round(a + (b - a) * amount);
        return Color.FromRgb(Part(from.R, to.R), Part(from.G, to.G), Part(from.B, to.B));
    }
}
