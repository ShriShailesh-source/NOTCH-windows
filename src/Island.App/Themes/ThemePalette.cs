using System.Windows;
using System.Windows.Media;
using Island.Core.Models;

namespace Island.App.Themes;

public sealed record ThemePalette(
    Color CapsuleBackground,
    Color DialogBackground,
    Color SecondarySurface,
    Color ElevatedCard,
    Color GlassHighlightBorder,
    Color TopHairline,
    Color PrimaryText,
    Color SecondaryText,
    Color MutedText,
    Color AccentPrimary,
    Color AccentSecondary,
    Color AccentForeground,
    Color SubtleControlFill,
    Color SubtleControlHover,
    Color ProgressTrack,
    double ShadowOpacity)
{
    public static (Color Primary, Color Secondary, Color Foreground) ResolveAccent(IslandAccentId accent, bool isLightTheme)
    {
        return accent switch
        {
            IslandAccentId.Champagne => (
                Color.FromRgb(230, 202, 182),
                Color.FromRgb(208, 178, 162),
                Color.FromRgb(14, 15, 18)),
            IslandAccentId.DuskRose => (
                Color.FromRgb(228, 182, 196),
                Color.FromRgb(210, 186, 178),
                Color.FromRgb(16, 13, 18)),
            IslandAccentId.SlateBlue => (
                Color.FromRgb(172, 196, 224),
                Color.FromRgb(192, 208, 226),
                Color.FromRgb(12, 16, 22)),
            _ => isLightTheme
                ? (Color.FromRgb(26, 28, 34), Color.FromRgb(82, 88, 102), Color.FromRgb(250, 250, 252))
                : (Color.FromRgb(232, 235, 242), Color.FromRgb(178, 185, 198), Color.FromRgb(12, 13, 16))
        };
    }

    public static ThemePalette ForTheme(IslandThemeId themeId, IslandAccentId accentId, double opacity)
    {
        byte bgAlpha = (byte)Math.Clamp((int)Math.Round(opacity * 255), 184, 255);
        bool isLight = themeId == IslandThemeId.PearlLight;
        var (acc1, acc2, accFg) = ResolveAccent(accentId, isLight);

        return themeId switch
        {
            IslandThemeId.PearlLight => new ThemePalette(
                CapsuleBackground: Color.FromArgb(bgAlpha, 249, 250, 252),
                DialogBackground: Color.FromArgb(252, 245, 246, 250),
                SecondarySurface: Color.FromRgb(234, 237, 243),
                ElevatedCard: Color.FromRgb(255, 255, 255),
                GlassHighlightBorder: Color.FromArgb(36, 0, 0, 0),
                TopHairline: Color.FromArgb(200, 255, 255, 255),
                PrimaryText: Color.FromRgb(18, 20, 26),
                SecondaryText: Color.FromRgb(70, 76, 88),       // High readability >= 6.8:1
                MutedText: Color.FromRgb(98, 104, 118),          // >= 4.8:1
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                SubtleControlFill: Color.FromArgb(16, 0, 0, 0),
                SubtleControlHover: Color.FromArgb(30, 0, 0, 0),
                ProgressTrack: Color.FromArgb(32, 0, 0, 0),
                ShadowOpacity: 0.24),

            IslandThemeId.CharcoalMinimal => new ThemePalette(
                CapsuleBackground: Color.FromArgb(bgAlpha, 18, 20, 25),
                DialogBackground: Color.FromArgb(252, 18, 20, 25),
                SecondarySurface: Color.FromRgb(27, 30, 37),
                ElevatedCard: Color.FromRgb(36, 40, 49),
                GlassHighlightBorder: Color.FromArgb(40, 255, 255, 255),
                TopHairline: Color.FromArgb(26, 255, 255, 255),
                PrimaryText: Color.FromRgb(246, 247, 249),
                SecondaryText: Color.FromRgb(196, 201, 212),    // Crisp legible secondary text
                MutedText: Color.FromRgb(154, 160, 174),        // Crisp legible metadata
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                SubtleControlFill: Color.FromArgb(22, 255, 255, 255),
                SubtleControlHover: Color.FromArgb(42, 255, 255, 255),
                ProgressTrack: Color.FromArgb(42, 255, 255, 255),
                ShadowOpacity: 0.54),

            IslandThemeId.DuskRose => new ThemePalette(
                CapsuleBackground: Color.FromArgb(bgAlpha, 14, 11, 16),
                DialogBackground: Color.FromArgb(252, 16, 13, 19),
                SecondarySurface: Color.FromRgb(26, 20, 29),
                ElevatedCard: Color.FromRgb(37, 29, 41),
                GlassHighlightBorder: Color.FromArgb(44, 232, 190, 204),
                TopHairline: Color.FromArgb(30, 240, 200, 212),
                PrimaryText: Color.FromRgb(248, 244, 246),
                SecondaryText: Color.FromRgb(208, 194, 202),
                MutedText: Color.FromRgb(166, 150, 160),
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                SubtleControlFill: Color.FromArgb(24, 240, 200, 212),
                SubtleControlHover: Color.FromArgb(44, 240, 200, 212),
                ProgressTrack: Color.FromArgb(42, 255, 255, 255),
                ShadowOpacity: 0.56),

            _ => new ThemePalette( // ObsidianGlass (high-legibility deep black Apple aesthetic)
                CapsuleBackground: Color.FromArgb(bgAlpha, 9, 10, 14),
                DialogBackground: Color.FromArgb(252, 12, 13, 18),
                SecondarySurface: Color.FromRgb(21, 23, 30),
                ElevatedCard: Color.FromRgb(31, 34, 43),
                GlassHighlightBorder: Color.FromArgb(38, 255, 255, 255),
                TopHairline: Color.FromArgb(24, 255, 255, 255),
                PrimaryText: Color.FromRgb(246, 246, 248),
                SecondaryText: Color.FromRgb(194, 199, 212),    // Upgraded from #A1A6B3 -> >= 8.2:1 contrast
                MutedText: Color.FromRgb(152, 158, 173),        // Upgraded from #6E7380 -> >= 5.4:1 contrast
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                SubtleControlFill: Color.FromArgb(22, 255, 255, 255),
                SubtleControlHover: Color.FromArgb(42, 255, 255, 255),
                ProgressTrack: Color.FromArgb(42, 255, 255, 255),
                ShadowOpacity: 0.56)
        };
    }

    public void ApplyToResourceDictionary(ResourceDictionary resources)
    {
        resources["Brush.CapsuleBg"] = new SolidColorBrush(CapsuleBackground);
        resources["Brush.DialogBg"] = new SolidColorBrush(DialogBackground);
        resources["Brush.SurfaceCard"] = new SolidColorBrush(SecondarySurface);
        resources["Brush.ElevatedCard"] = new SolidColorBrush(ElevatedCard);
        resources["Brush.GlassBorder"] = new SolidColorBrush(GlassHighlightBorder);
        resources["Brush.TopHairline"] = new SolidColorBrush(TopHairline);
        resources["Brush.TextPrimary"] = new SolidColorBrush(PrimaryText);
        resources["Brush.TextSecondary"] = new SolidColorBrush(SecondaryText);
        resources["Brush.TextMuted"] = new SolidColorBrush(MutedText);
        resources["Brush.AccentPrimary"] = new SolidColorBrush(AccentPrimary);
        resources["Brush.AccentSecondary"] = new SolidColorBrush(AccentSecondary);
        resources["Brush.AccentForeground"] = new SolidColorBrush(AccentForeground);
        resources["Brush.ControlFill"] = new SolidColorBrush(SubtleControlFill);
        resources["Brush.ControlHover"] = new SolidColorBrush(SubtleControlHover);
        resources["Brush.ProgressTrack"] = new SolidColorBrush(ProgressTrack);
        resources["Value.ShadowOpacity"] = ShadowOpacity;
    }
}
