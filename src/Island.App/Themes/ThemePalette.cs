using System.Windows;
using System.Windows.Media;
using Island.Core.Models;
using Microsoft.Win32;

namespace Island.App.Themes;

public sealed record ThemePalette(
    Color CapsuleBackground,
    Color DialogBackground,
    Color SecondarySurface,
    Color SurfaceSubtle,
    Color ElevatedCard,
    Color GlassHighlightBorder,
    Color TopHairline,
    Color AuroraEdge,
    Color PrimaryText,
    Color SecondaryText,
    Color MutedText,
    Color AccentPrimary,
    Color AccentSecondary,
    Color AccentForeground,
    Color ActivityDownload,
    Color ActivityAgent,
    Color ActivitySystem,
    Color ActivityNotification,
    Color StatusSuccess,
    Color StatusWarning,
    Color StatusError,
    Color SubtleControlFill,
    Color SubtleControlHover,
    Color ProgressTrack,
    double ShadowOpacity)
{
    public static IslandThemeId ResolveEffectiveTheme(IslandThemeId themeId)
    {
        if (themeId != IslandThemeId.System)
            return themeId;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int appsLight && appsLight == 1)
                return IslandThemeId.PearlLight;
        }
        catch
        {
            // Fall back cleanly to dark graphite if registry personalization is unavailable
        }

        return IslandThemeId.ObsidianGlass;
    }

    public static bool IsSystemReducedMotionEnabled()
    {
        try
        {
            return !SystemParameters.ClientAreaAnimation;
        }
        catch
        {
            return false;
        }
    }

    public static (Color Primary, Color Secondary, Color Foreground) ResolveAccent(IslandAccentId accent, bool isLightTheme)
    {
        return accent switch
        {
            IslandAccentId.IceBlue => isLightTheme
                ? (Color.FromRgb(18, 108, 212), Color.FromRgb(106, 76, 206), Color.FromRgb(255, 255, 255))
                : (Color.FromRgb(124, 196, 255), Color.FromRgb(157, 132, 246), Color.FromRgb(10, 14, 22)),
            IslandAccentId.Violet => isLightTheme
                ? (Color.FromRgb(104, 72, 202), Color.FromRgb(24, 114, 214), Color.FromRgb(255, 255, 255))
                : (Color.FromRgb(157, 132, 246), Color.FromRgb(124, 196, 255), Color.FromRgb(12, 11, 20)),
            IslandAccentId.Champagne => isLightTheme
                ? (Color.FromRgb(144, 96, 62), Color.FromRgb(118, 82, 62), Color.FromRgb(255, 255, 255))
                : (Color.FromRgb(230, 202, 182), Color.FromRgb(208, 178, 162), Color.FromRgb(14, 15, 18)),
            IslandAccentId.DuskRose => isLightTheme
                ? (Color.FromRgb(156, 74, 104), Color.FromRgb(126, 78, 96), Color.FromRgb(255, 255, 255))
                : (Color.FromRgb(228, 182, 196), Color.FromRgb(210, 186, 178), Color.FromRgb(16, 13, 18)),
            IslandAccentId.SlateBlue => isLightTheme
                ? (Color.FromRgb(42, 98, 154), Color.FromRgb(86, 98, 148), Color.FromRgb(255, 255, 255))
                : (Color.FromRgb(152, 186, 228), Color.FromRgb(172, 178, 224), Color.FromRgb(12, 16, 22)),
            _ => isLightTheme
                ? (Color.FromRgb(26, 28, 34), Color.FromRgb(82, 88, 102), Color.FromRgb(250, 250, 252))
                : (Color.FromRgb(232, 235, 242), Color.FromRgb(178, 185, 198), Color.FromRgb(12, 13, 16))
        };
    }

    public static ThemePalette ForTheme(IslandThemeId themeId, IslandAccentId accentId, double opacity)
    {
        var effectiveTheme = ResolveEffectiveTheme(themeId);
        byte bgAlpha = (byte)Math.Clamp((int)Math.Round(opacity * 255), 184, 255);
        bool isLight = effectiveTheme == IslandThemeId.PearlLight;
        var (acc1, acc2, accFg) = ResolveAccent(accentId, isLight);

        // Activity-aware restrained palette (consistent across themes)
        var dlAccent = isLight ? Color.FromRgb(15, 98, 220) : Color.FromRgb(124, 196, 255);      // Ice blue
        var agAccent = isLight ? Color.FromRgb(105, 65, 198) : Color.FromRgb(157, 132, 246);     // Muted violet
        var sysAccent = isLight ? Color.FromRgb(23, 128, 77) : Color.FromRgb(92, 214, 156);      // Restrained emerald
        var notifAccent = isLight ? Color.FromRgb(30, 34, 43) : Color.FromRgb(240, 243, 249);    // Neutral crisp white
        var warnColor = isLight ? Color.FromRgb(181, 110, 12) : Color.FromRgb(242, 180, 92);     // Warm amber
        var errColor = isLight ? Color.FromRgb(198, 54, 54) : Color.FromRgb(235, 122, 122);      // Muted red
        var edgeColor = Color.FromArgb(isLight ? (byte)110 : (byte)135, acc1.R, acc1.G, acc1.B);

        return effectiveTheme switch
        {
            IslandThemeId.PearlLight => new ThemePalette(
                CapsuleBackground: Color.FromArgb(bgAlpha, 248, 249, 252),
                DialogBackground: Color.FromArgb(252, 244, 246, 250),
                SecondarySurface: Color.FromRgb(234, 237, 243),
                SurfaceSubtle: Color.FromRgb(240, 243, 248),
                ElevatedCard: Color.FromRgb(255, 255, 255),
                GlassHighlightBorder: Color.FromArgb(36, 0, 0, 0),
                TopHairline: Color.FromArgb(200, 255, 255, 255),
                AuroraEdge: edgeColor,
                PrimaryText: Color.FromRgb(18, 20, 26),
                SecondaryText: Color.FromRgb(70, 76, 88),
                MutedText: Color.FromRgb(98, 104, 118),
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                ActivityDownload: dlAccent,
                ActivityAgent: agAccent,
                ActivitySystem: sysAccent,
                ActivityNotification: notifAccent,
                StatusSuccess: sysAccent,
                StatusWarning: warnColor,
                StatusError: errColor,
                SubtleControlFill: Color.FromArgb(16, 0, 0, 0),
                SubtleControlHover: Color.FromArgb(30, 0, 0, 0),
                ProgressTrack: Color.FromArgb(32, 0, 0, 0),
                ShadowOpacity: 0.24),

            IslandThemeId.CharcoalMinimal => new ThemePalette(
                CapsuleBackground: Color.FromArgb(bgAlpha, 18, 20, 25),
                DialogBackground: Color.FromArgb(252, 18, 20, 25),
                SecondarySurface: Color.FromRgb(26, 29, 36),
                SurfaceSubtle: Color.FromRgb(22, 25, 31),
                ElevatedCard: Color.FromRgb(35, 39, 48),
                GlassHighlightBorder: Color.FromArgb(40, 255, 255, 255),
                TopHairline: Color.FromArgb(26, 255, 255, 255),
                AuroraEdge: edgeColor,
                PrimaryText: Color.FromRgb(246, 247, 249),
                SecondaryText: Color.FromRgb(196, 201, 212),
                MutedText: Color.FromRgb(154, 160, 174),
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                ActivityDownload: dlAccent,
                ActivityAgent: agAccent,
                ActivitySystem: sysAccent,
                ActivityNotification: notifAccent,
                StatusSuccess: sysAccent,
                StatusWarning: warnColor,
                StatusError: errColor,
                SubtleControlFill: Color.FromArgb(22, 255, 255, 255),
                SubtleControlHover: Color.FromArgb(42, 255, 255, 255),
                ProgressTrack: Color.FromArgb(42, 255, 255, 255),
                ShadowOpacity: 0.54),

            IslandThemeId.DuskRose => new ThemePalette(
                CapsuleBackground: Color.FromArgb(bgAlpha, 14, 11, 16),
                DialogBackground: Color.FromArgb(252, 16, 13, 19),
                SecondarySurface: Color.FromRgb(26, 20, 29),
                SurfaceSubtle: Color.FromRgb(21, 16, 24),
                ElevatedCard: Color.FromRgb(37, 29, 41),
                GlassHighlightBorder: Color.FromArgb(44, 232, 190, 204),
                TopHairline: Color.FromArgb(30, 240, 200, 212),
                AuroraEdge: edgeColor,
                PrimaryText: Color.FromRgb(248, 244, 246),
                SecondaryText: Color.FromRgb(208, 194, 202),
                MutedText: Color.FromRgb(166, 150, 160),
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                ActivityDownload: dlAccent,
                ActivityAgent: agAccent,
                ActivitySystem: sysAccent,
                ActivityNotification: notifAccent,
                StatusSuccess: sysAccent,
                StatusWarning: warnColor,
                StatusError: errColor,
                SubtleControlFill: Color.FromArgb(24, 240, 200, 212),
                SubtleControlHover: Color.FromArgb(44, 240, 200, 212),
                ProgressTrack: Color.FromArgb(42, 255, 255, 255),
                ShadowOpacity: 0.56),

            _ => new ThemePalette( // ObsidianGlass (v9 graphite / near-black layered charcoal)
                CapsuleBackground: Color.FromArgb(bgAlpha, 10, 11, 15),
                DialogBackground: Color.FromArgb(252, 12, 14, 19),
                SecondarySurface: Color.FromRgb(20, 23, 30),
                SurfaceSubtle: Color.FromRgb(15, 17, 23),
                ElevatedCard: Color.FromRgb(30, 34, 44),
                GlassHighlightBorder: Color.FromArgb(36, 255, 255, 255),
                TopHairline: Color.FromArgb(28, 255, 255, 255),
                AuroraEdge: edgeColor,
                PrimaryText: Color.FromRgb(245, 247, 250),
                SecondaryText: Color.FromRgb(194, 200, 214),
                MutedText: Color.FromRgb(150, 157, 174),
                AccentPrimary: acc1,
                AccentSecondary: acc2,
                AccentForeground: accFg,
                ActivityDownload: dlAccent,
                ActivityAgent: agAccent,
                ActivitySystem: sysAccent,
                ActivityNotification: notifAccent,
                StatusSuccess: sysAccent,
                StatusWarning: warnColor,
                StatusError: errColor,
                SubtleControlFill: Color.FromArgb(20, 255, 255, 255),
                SubtleControlHover: Color.FromArgb(40, 255, 255, 255),
                ProgressTrack: Color.FromArgb(40, 255, 255, 255),
                ShadowOpacity: 0.56)
        };
    }

    public void ApplyToResourceDictionary(ResourceDictionary resources)
        => ApplyToResourceDictionary(resources, 1.0);

    public void ApplyToResourceDictionary(ResourceDictionary resources, double cornerRadiusScale)
    {
        double rScale = Math.Clamp(cornerRadiusScale, 0.8, 1.25);

        resources["Brush.CapsuleBg"] = new SolidColorBrush(CapsuleBackground);
        resources["Brush.DialogBg"] = new SolidColorBrush(DialogBackground);
        resources["Brush.SurfaceCard"] = new SolidColorBrush(SecondarySurface);
        resources["Brush.SurfaceSubtle"] = new SolidColorBrush(SurfaceSubtle);
        resources["Brush.ElevatedCard"] = new SolidColorBrush(ElevatedCard);
        resources["Brush.GlassBorder"] = new SolidColorBrush(GlassHighlightBorder);
        resources["Brush.TopHairline"] = new SolidColorBrush(TopHairline);
        resources["Brush.AuroraEdge"] = new SolidColorBrush(AuroraEdge);
        resources["Brush.TextPrimary"] = new SolidColorBrush(PrimaryText);
        resources["Brush.TextSecondary"] = new SolidColorBrush(SecondaryText);
        resources["Brush.TextMuted"] = new SolidColorBrush(MutedText);
        resources["Brush.AccentPrimary"] = new SolidColorBrush(AccentPrimary);
        resources["Brush.AccentSecondary"] = new SolidColorBrush(AccentSecondary);
        resources["Brush.AccentForeground"] = new SolidColorBrush(AccentForeground);
        resources["Brush.ActivityDownload"] = new SolidColorBrush(ActivityDownload);
        resources["Brush.ActivityAgent"] = new SolidColorBrush(ActivityAgent);
        resources["Brush.ActivitySystem"] = new SolidColorBrush(ActivitySystem);
        resources["Brush.ActivityNotification"] = new SolidColorBrush(ActivityNotification);
        resources["Brush.StatusSuccess"] = new SolidColorBrush(StatusSuccess);
        resources["Brush.StatusWarning"] = new SolidColorBrush(StatusWarning);
        resources["Brush.StatusError"] = new SolidColorBrush(StatusError);
        resources["Brush.ControlFill"] = new SolidColorBrush(SubtleControlFill);
        resources["Brush.ControlHover"] = new SolidColorBrush(SubtleControlHover);
        resources["Brush.ProgressTrack"] = new SolidColorBrush(ProgressTrack);
        resources["Value.ShadowOpacity"] = ShadowOpacity;
        resources["Brush.Progress"] = new SolidColorBrush(AccentPrimary);
        resources["Brush.Ring"] = new SolidColorBrush(ActivitySystem);

        resources["Radius.Card"] = new CornerRadius(Math.Round(14.0 * rScale, 1));
        resources["Radius.Control"] = new CornerRadius(Math.Round(10.0 * rScale, 1));
        resources["Radius.Badge"] = new CornerRadius(Math.Round(8.0 * rScale, 1));
        resources["Radius.Pill"] = new CornerRadius(Math.Round(14.0 * rScale, 1));
    }
}
