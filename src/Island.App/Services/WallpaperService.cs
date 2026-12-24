using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Island.Core.Interop;
using Island.Core.Services;

namespace Island.App.Services;

public sealed record WallpaperPreset(
    string Id,
    string Title,
    string Subtitle,
    string PaletteDescription,
    string FilePath,
    string[] Swatches);

public sealed class WallpaperService
{
    public string WallpaperDirectory { get; }

    public WallpaperService(string? customDirectory = null)
    {
        WallpaperDirectory = customDirectory ?? ResolveWallpaperDirectory();
    }

    private static string ResolveWallpaperDirectory()
    {
        var baseDir = AppContext.BaseDirectory;
        var bundled = Path.Combine(baseDir, "assets", "wallpapers");
        if (Directory.Exists(bundled))
            return bundled;

        var dev = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "assets", "wallpapers"));
        if (Directory.Exists(dev))
            return dev;

        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ISLAND",
            "wallpapers");
        Directory.CreateDirectory(appData);
        return appData;
    }

    public IReadOnlyList<WallpaperPreset> GetPresets()
    {
        EnsureBuiltInWallpapersExist();

        return new List<WallpaperPreset>
        {
            new(
                Id: "charcoal-landscape",
                Title: "Charcoal Landscape",
                Subtitle: "Deep near-black alpine contours under quiet zenith light",
                PaletteDescription: "Obsidian · Deep Charcoal · Silver",
                FilePath: Path.Combine(WallpaperDirectory, "aurora-charcoal-landscape.png"),
                Swatches: new[] { "#0A0B0E", "#191C23", "#4B5260", "#BFC5D2" }),
            new(
                Id: "monochrome-mountain",
                Title: "Monochrome Peaks",
                Subtitle: "Soft monochromatic mountain silhouettes veiled in diffused mist",
                PaletteDescription: "Slate · Cool Ash · Cloud Mist",
                FilePath: Path.Combine(WallpaperDirectory, "aurora-monochrome-mountain.png"),
                Swatches: new[] { "#16181E", "#2C313B", "#6D7482", "#D5D9E2" }),
            new(
                Id: "muted-sandstone",
                Title: "Muted Sandstone",
                Subtitle: "Layered desert ridges bathed in warm taupe twilight",
                PaletteDescription: "Slate Night · Taupe · Warm Sand",
                FilePath: Path.Combine(WallpaperDirectory, "aurora-muted-sandstone.png"),
                Swatches: new[] { "#121114", "#322A28", "#8B786B", "#DECAB8" }),
            new(
                Id: "dusk-rose",
                Title: "Subtle Dusk Rose",
                Subtitle: "Nocturnal horizon brushed with restrained dusty rose-quartz",
                PaletteDescription: "Midnight Plum · Muted Rose · Ivory",
                FilePath: Path.Combine(WallpaperDirectory, "aurora-dusk-rose.png"),
                Swatches: new[] { "#0F0B12", "#2C1E29", "#98687A", "#E6BECB" }),
            new(
                Id: "abstract-gradient",
                Title: "Aurora Silk",
                Subtitle: "Minimal architectural light arc with ultra-fine matte grain",
                PaletteDescription: "Near-Black · Graphite · Soft Silver",
                FilePath: Path.Combine(WallpaperDirectory, "aurora-abstract-gradient.png"),
                Swatches: new[] { "#08090C", "#161922", "#3A4254", "#C8D0DF" })
        };
    }

    private static string PreviousWallpaperFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ISLAND", "previous-wallpaper.txt");

    private readonly HashSet<string> _appliedByUs = new(StringComparer.OrdinalIgnoreCase);

    // Keeps the user's own wallpaper, not one of ours picked a moment ago.
    private void RememberCurrentWallpaper(string next)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var current = key?.GetValue("WallPaper") as string;
            _appliedByUs.Add(next);
            if (string.IsNullOrWhiteSpace(current) || _appliedByUs.Contains(current) ||
                current.Contains("aurora-", StringComparison.OrdinalIgnoreCase))
                return;
            Directory.CreateDirectory(Path.GetDirectoryName(PreviousWallpaperFile)!);
            File.WriteAllText(PreviousWallpaperFile, current);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not remember the current wallpaper: {ex.Message}");
        }
    }

    public bool RestorePreviousWallpaper()
    {
        try
        {
            if (!File.Exists(PreviousWallpaperFile)) return false;
            var previous = File.ReadAllText(PreviousWallpaperFile).Trim();
            return File.Exists(previous) && NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETDESKWALLPAPER, 0, previous,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not restore the previous wallpaper: {ex.Message}");
            return false;
        }
    }

    public bool ApplyWallpaper(string filePath)
    {
        if (!File.Exists(filePath))
            return false;

        try
        {
            RememberCurrentWallpaper(filePath);
            bool ok = NativeMethods.SystemParametersInfo(
                NativeMethods.SPI_SETDESKWALLPAPER,
                0,
                filePath,
                NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE);

            if (ok)
                AppLogger.Info($"User applied wallpaper: {filePath}");
            else
                AppLogger.Warn($"SystemParametersInfo failed for wallpaper: {filePath}");

            return ok;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to apply desktop wallpaper.", ex);
            return false;
        }
    }

    public void EnsureBuiltInWallpapersExist()
    {
        try
        {
            Directory.CreateDirectory(WallpaperDirectory);

            CreateMountainIfMissing(
                Path.Combine(WallpaperDirectory, "aurora-charcoal-landscape.png"),
                skyTop: Color.FromRgb(8, 9, 12),
                skyMid: Color.FromRgb(20, 23, 30),
                skyHorizon: Color.FromRgb(64, 70, 82),
                glowColor: Color.FromArgb(68, 195, 205, 222),
                ridgeColors: new[]
                {
                    Color.FromRgb(31, 35, 44),
                    Color.FromRgb(21, 24, 31),
                    Color.FromRgb(13, 15, 20),
                    Color.FromRgb(8, 9, 12)
                },
                seed: 101);

            CreateMountainIfMissing(
                Path.Combine(WallpaperDirectory, "aurora-monochrome-mountain.png"),
                skyTop: Color.FromRgb(20, 23, 29),
                skyMid: Color.FromRgb(48, 53, 63),
                skyHorizon: Color.FromRgb(132, 139, 152),
                glowColor: Color.FromArgb(88, 225, 230, 240),
                ridgeColors: new[]
                {
                    Color.FromRgb(84, 90, 102),
                    Color.FromRgb(56, 61, 71),
                    Color.FromRgb(34, 38, 46),
                    Color.FromRgb(18, 20, 26)
                },
                seed: 404);

            CreateMountainIfMissing(
                Path.Combine(WallpaperDirectory, "aurora-muted-sandstone.png"),
                skyTop: Color.FromRgb(13, 12, 15),
                skyMid: Color.FromRgb(40, 34, 33),
                skyHorizon: Color.FromRgb(182, 154, 133),
                glowColor: Color.FromArgb(90, 228, 198, 174),
                ridgeColors: new[]
                {
                    Color.FromRgb(72, 60, 56),
                    Color.FromRgb(45, 38, 36),
                    Color.FromRgb(25, 21, 22),
                    Color.FromRgb(12, 10, 12)
                },
                seed: 202);

            CreateMountainIfMissing(
                Path.Combine(WallpaperDirectory, "aurora-dusk-rose.png"),
                skyTop: Color.FromRgb(11, 9, 15),
                skyMid: Color.FromRgb(42, 27, 39),
                skyHorizon: Color.FromRgb(210, 158, 174),
                glowColor: Color.FromArgb(94, 238, 186, 202),
                ridgeColors: new[]
                {
                    Color.FromRgb(78, 51, 64),
                    Color.FromRgb(48, 32, 42),
                    Color.FromRgb(26, 18, 25),
                    Color.FromRgb(11, 9, 13)
                },
                seed: 303);

            CreateAbstractGradientIfMissing(
                Path.Combine(WallpaperDirectory, "aurora-abstract-gradient.png"),
                seed: 505);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not generate built-in wallpapers: {ex.Message}");
        }
    }

    private static void CreateMountainIfMissing(
        string outputPath,
        Color skyTop,
        Color skyMid,
        Color skyHorizon,
        Color glowColor,
        Color[] ridgeColors,
        int seed)
    {
        if (File.Exists(outputPath))
            return;

        const int width = 2560;
        const int height = 1600;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var skyBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            skyBrush.GradientStops.Add(new GradientStop(skyTop, 0.0));
            skyBrush.GradientStops.Add(new GradientStop(skyMid, 0.44));
            skyBrush.GradientStops.Add(new GradientStop(skyHorizon, 0.78));
            skyBrush.GradientStops.Add(new GradientStop(ridgeColors[^1], 1.0));
            dc.DrawRectangle(skyBrush, null, new Rect(0, 0, width, height));

            var sunGlow = new RadialGradientBrush(glowColor, Color.FromArgb(0, glowColor.R, glowColor.G, glowColor.B))
            {
                Center = new Point(0.5, 0.56),
                GradientOrigin = new Point(0.5, 0.56),
                RadiusX = 0.55,
                RadiusY = 0.35
            };
            dc.DrawRectangle(sunGlow, null, new Rect(0, 0, width, height));

            var rng = new Random(seed);
            for (int i = 0; i < 80; i++)
            {
                double sx = rng.NextDouble() * width;
                double sy = rng.NextDouble() * height * 0.40;
                double r = 0.6 + rng.NextDouble() * 1.0;
                byte alpha = (byte)(30 + rng.Next(65));
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(alpha, 255, 250, 246)), null, new Point(sx, sy), r, r);
            }

            double[] baseHeights = { 0.56, 0.63, 0.72, 0.82 };
            double[] amplitudes = { 170, 145, 115, 78 };

            for (int layer = 0; layer < ridgeColors.Length; layer++)
            {
                var geo = BuildMountainGeometry(width, height, baseHeights[layer], amplitudes[layer], seed + layer * 47);

                var ridgeBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                var c = ridgeColors[layer];
                ridgeBrush.GradientStops.Add(new GradientStop(c, 0.0));
                ridgeBrush.GradientStops.Add(new GradientStop(Color.FromRgb((byte)(c.R * 0.65), (byte)(c.G * 0.65), (byte)(c.B * 0.65)), 1.0));
                dc.DrawGeometry(ridgeBrush, null, geo);

                if (layer < ridgeColors.Length - 1)
                {
                    var mistBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                    mistBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, skyHorizon.R, skyHorizon.G, skyHorizon.B), 0.0));
                    mistBrush.GradientStops.Add(new GradientStop(Color.FromArgb(24, skyHorizon.R, skyHorizon.G, skyHorizon.B), 0.5));
                    mistBrush.GradientStops.Add(new GradientStop(Color.FromArgb(0, skyHorizon.R, skyHorizon.G, skyHorizon.B), 1.0));
                    double yMist = height * baseHeights[layer] + 20;
                    dc.DrawRectangle(mistBrush, null, new Rect(0, yMist, width, 160));
                }
            }
        }

        RenderDitheredPng(visual, width, height, seed, outputPath);
    }

    private static void CreateAbstractGradientIfMissing(string outputPath, int seed)
    {
        if (File.Exists(outputPath))
            return;

        const int width = 2560;
        const int height = 1600;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var baseGrad = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
            baseGrad.GradientStops.Add(new GradientStop(Color.FromRgb(8, 9, 12), 0.0));
            baseGrad.GradientStops.Add(new GradientStop(Color.FromRgb(18, 21, 29), 0.45));
            baseGrad.GradientStops.Add(new GradientStop(Color.FromRgb(36, 42, 56), 0.78));
            baseGrad.GradientStops.Add(new GradientStop(Color.FromRgb(10, 11, 16), 1.0));
            dc.DrawRectangle(baseGrad, null, new Rect(0, 0, width, height));

            // Soft sweeping architectural ribbon
            var arc1 = new RadialGradientBrush(
                Color.FromArgb(95, 182, 194, 218),
                Color.FromArgb(0, 182, 194, 218))
            {
                Center = new Point(0.68, 0.58),
                GradientOrigin = new Point(0.68, 0.58),
                RadiusX = 0.55,
                RadiusY = 0.42
            };
            dc.DrawRectangle(arc1, null, new Rect(0, 0, width, height));

            var arc2 = new RadialGradientBrush(
                Color.FromArgb(62, 226, 190, 184),
                Color.FromArgb(0, 226, 190, 184))
            {
                Center = new Point(0.28, 0.72),
                GradientOrigin = new Point(0.28, 0.72),
                RadiusX = 0.48,
                RadiusY = 0.36
            };
            dc.DrawRectangle(arc2, null, new Rect(0, 0, width, height));

            // Subtle dark foreground curve for calm contrast
            var wave = new StreamGeometry();
            using (var ctx = wave.Open())
            {
                ctx.BeginFigure(new Point(0, height * 0.64), true, true);
                ctx.BezierTo(
                    new Point(width * 0.35, height * 0.52),
                    new Point(width * 0.68, height * 0.80),
                    new Point(width, height * 0.60),
                    false, true);
                ctx.LineTo(new Point(width, height), false, false);
                ctx.LineTo(new Point(0, height), false, false);
            }
            wave.Freeze();

            var waveFill = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            waveFill.GradientStops.Add(new GradientStop(Color.FromArgb(145, 12, 14, 19), 0.0));
            waveFill.GradientStops.Add(new GradientStop(Color.FromArgb(245, 7, 8, 11), 1.0));
            dc.DrawGeometry(waveFill, null, wave);
        }

        RenderDitheredPng(visual, width, height, seed, outputPath);
    }

    private static void RenderDitheredPng(DrawingVisual visual, int width, int height, int seed, string outputPath)
    {
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        var pixels = new byte[width * height * 4];
        rtb.CopyPixels(pixels, width * 4, 0);
        uint state = (uint)(seed * 747796405 + 2891336453);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            state = state * 1664525u + 1013904223u;
            int noise = (int)((state >> 29) & 0x3) - 1;
            pixels[i] = (byte)Math.Clamp(pixels[i] + noise, 0, 255);
            pixels[i + 1] = (byte)Math.Clamp(pixels[i + 1] + noise, 0, 255);
            pixels[i + 2] = (byte)Math.Clamp(pixels[i + 2] + noise, 0, 255);
        }

        var finalBmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        using var fs = File.Create(outputPath);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(finalBmp));
        encoder.Save(fs);
    }

    private static StreamGeometry BuildMountainGeometry(int width, int height, double baseFraction, double amplitude, int seed)
    {
        var rng = new Random(seed);
        double p1 = rng.NextDouble() * Math.PI * 2;
        double p2 = rng.NextDouble() * Math.PI * 2;
        double p3 = rng.NextDouble() * Math.PI * 2;
        double p4 = rng.NextDouble() * Math.PI * 2;

        var geo = new StreamGeometry();
        using var ctx = geo.Open();
        const int steps = 160;

        double EvalY(double nx)
        {
            double ridge1 = 1.0 - Math.Abs(Math.Sin(nx * 2.4 + p1));
            double ridge2 = 1.0 - Math.Abs(Math.Sin(nx * 5.3 + p2));
            double wave = 0.5 + 0.5 * Math.Sin(nx * 10.7 + p3);
            double micro = 0.5 + 0.5 * Math.Sin(nx * 23.0 + p4);
            double h = 0.52 * ridge1 + 0.28 * ridge2 + 0.14 * wave + 0.06 * micro;
            return height * baseFraction - h * amplitude;
        }

        ctx.BeginFigure(new Point(0, EvalY(0)), isFilled: true, isClosed: true);
        for (int i = 1; i <= steps; i++)
        {
            double nx = (double)i / steps;
            ctx.LineTo(new Point(nx * width, EvalY(nx)), isStroked: false, isSmoothJoin: true);
        }

        ctx.LineTo(new Point(width, height), isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(0, height), isStroked: false, isSmoothJoin: false);
        geo.Freeze();
        return geo;
    }
}
