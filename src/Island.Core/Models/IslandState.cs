namespace Island.Core.Models;

public enum IslandState
{
    Compact = 0,
    ExpandedHub = 1,
    Media = 2,
    Calendar = 3,
    SystemStatus = 4,
    Notification = 5,
    LiveActivity = 6,
    AgentActivity = 7,
    Intelligence = 8,
    DailyCompanion = 9,
    ControlCentre = 10,
    MiniTools = 11,
    FileDrop = 12,
    StylePicker = 13
}

public enum IslandPositionAnchor
{
    TopLeft = 0,
    TopCenter = 1,
    TopRight = 2
}

public enum IslandVisibilityMode
{
    Automatic = 0,
    AlwaysVisible = 1,
    HiddenUntilInvoked = 2
}

public enum HoverSensitivity
{
    Low = 0,
    Balanced = 1,
    High = 2
}

public enum IslandWindowLayer
{
    Background = 0,
    InteractiveOverlay = 1,
    FullscreenHidden = 2
}

public enum IslandPositionPreset
{
    TopEdge = 0,
    Standard = 1,
    BelowTabs = 2,
    Custom = 3
}

public enum IslandThemeId
{
    ObsidianGlass = 0,
    CharcoalMinimal = 1,
    DuskRose = 2,
    PearlLight = 3,
    System = 4
}

public enum IslandAccentId
{
    Silver = 0,
    Champagne = 1,
    DuskRose = 2,
    SlateBlue = 3,
    IceBlue = 4,
    Violet = 5
}

public enum AnimationIntensity
{
    Subtle = 0,
    Balanced = 1,
    Expressive = 2
}

public enum HomeScreenStyle
{
    Classic = 0,
    // 1 and 2 were Colour wash and Cover glow
    RecordDeck = 3,
    DotMatrix = 4,
    Titanium = 5,
    Studio = 6,
    Stealth = 7
}

public enum CompactAppearanceStyle
{
    Ambient = 0,
    Minimal = 1
}

public readonly record struct IslandGeometry(double Width, double Height, double CornerRadius)
{
    public static IslandGeometry Lerp(IslandGeometry from, IslandGeometry to, double t)
    {
        return new IslandGeometry(
            from.Width + (to.Width - from.Width) * t,
            from.Height + (to.Height - from.Height) * t,
            from.CornerRadius + (to.CornerRadius - from.CornerRadius) * t);
    }
}
