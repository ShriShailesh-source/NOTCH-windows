using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Island.App.Animation;
using Island.App.Controls;
using Island.App.Themes;
using Island.Core.Models;

namespace Island.App.Views;

/// <summary>Puts the chosen look on the island: the pill, every panel, the boards, the lights and the pets.</summary>
public partial class IslandWindow
{
    private IslandStyle? _look;
    private (HomeScreenStyle Style, IslandThemeId Theme, IslandAccentId Accent, double Opacity, double Corners, Color? Cover)? _lookShown;
    private ResourceDictionary? _islandLook;
    private readonly Dictionary<FrameworkElement, ResourceDictionary> _screenLooks = new();
    private Color? _pillAccent;
    private ActivityVisualKind _pillKind;
    private bool _agentScreenShowsDownloads;
    private HomeScreenStyle? _tryStyle;

    /// <summary>The look being tried in the picker, or else the one that was chosen.</summary>
    private HomeScreenStyle ShownStyle => _tryStyle ?? _settings.HomeStyle;

    internal AppSettings QaSettings => _settings;
    internal void QaApplySettings(AppSettings settings) => ApplyThemeAndSettings(settings);

    /// <summary>Finds colours and text styles the way the screen on show sees them.</summary>
    private readonly struct ShadeFinder(FrameworkElement where)
    {
        public object this[string key] => where.FindResource(key);
    }

    private ShadeFinder Shade => new(ScreenFor(_stateMachine.CurrentState) ?? this);

    private FrameworkElement? ScreenFor(IslandState state) => state switch
    {
        IslandState.Media => MediaPanel,
        IslandState.Calendar => CalendarPanel,
        IslandState.SystemStatus => SystemPanel,
        IslandState.LiveActivity => LiveActivityPanel,
        IslandState.AgentActivity => AgentActivityPanel,
        IslandState.Intelligence => IntelligencePanel,
        IslandState.DailyCompanion => DailyCompanionPanel,
        IslandState.ControlCentre => ControlCentrePanel,
        IslandState.MiniTools => MiniToolsPanel,
        IslandState.FileDrop => FileDropPanel,
        IslandState.StylePicker => StylePickerPanel,
        _ => null
    };

    /// <summary>True when the island looks different from before.</summary>
    private bool ApplyLook()
    {
        var wanted = (ShownStyle, ThemePalette.ResolveEffectiveTheme(_settings.Theme), _settings.Accent, _settings.Opacity,
            _settings.CornerRadiusScale, ShownStyle == HomeScreenStyle.CoverGlow ? CoverColour() : null);
        if (_look is not null && _lookShown == wanted)
            return false;
        if (_lookShown is { } before && (before.Style != wanted.ShownStyle || before.Cover != wanted.Item6))
            FadeFromOldLook();
        _lookShown = wanted;

        // The colour theme is for every window; the look goes on top of it, on the island only
        ThemePalette.ForTheme(_settings.Theme, _settings.Accent, _settings.Opacity)
            .ApplyToResourceDictionary(Application.Current.Resources, _settings.CornerRadiusScale);
        var dressed = _settings.Clone();
        dressed.HomeStyle = ShownStyle;
        var look = _look = new IslandStyle(dressed, wanted.Item6);
        var old = _islandLook;
        _islandLook = look.Island(_settings.CornerRadiusScale);
        Resources.MergedDictionaries.Add(_islandLook);
        if (old is not null)
            Resources.MergedDictionaries.Remove(old);
        _baseShadowOpacity = look.Palette.ShadowOpacity;

        var palette = look.Palette;
        (FrameworkElement Screen, Color Accent)[] screens =
        {
            (MediaPanel, look.Media), (CalendarPanel, palette.ActivityDownload), (SystemPanel, palette.ActivitySystem),
            (LiveActivityPanel, palette.ActivitySystem), (IntelligencePanel, palette.ActivityAgent),
            (AgentActivityPanel, _agentScreenShowsDownloads ? palette.ActivityDownload : palette.ActivityAgent),
            (DailyCompanionPanel, Color.FromRgb(0xF2, 0xB8, 0x80)), (ControlCentrePanel, palette.ActivityDownload),
            (MiniToolsPanel, palette.ActivityAgent), (FileDropPanel, palette.ActivityDownload),
            (StylePickerPanel, palette.ActivityAgent),
            (HubAgentsBtn, palette.ActivityAgent), (HubMediaBtn, look.Media),
            (HubCalendarBtn, palette.ActivityDownload), (HubSystemBtn, palette.ActivitySystem)
        };
        foreach (var (screen, accent) in screens)
            Dress(screen, accent);

        bool record = look.Id == HomeScreenStyle.RecordDeck;
        double corner = record ? 47 : 21;
        MediaArtFrame.CornerRadius = new CornerRadius(record ? 48 : 22);
        MediaArtImage.Clip = new RectangleGeometry(new Rect(0, 0, 94, 94), corner, corner);
        MediaArtHole.Visibility = record ? Visibility.Visible : Visibility.Collapsed;

        FlapBoard.Look = look;
        DoneSign.Dress(look);
        Peeker.Body = new SolidColorBrush(look.Pet);
        if (_walkingPet is not null)
            _walkingPet.Skin = look.Pet;
        LiquidLight.Paint(look.EdgeLight);
        DailyCompanionPanel.Look = look;

        _glowArtBytes = null; // the music screen's own colours depend on the look too
        UpdateMediaGlow();
        _pillAccent = null;
        ShowBackdrop(_stateMachine.CurrentState);
        return true;
    }

    private void Dress(FrameworkElement screen, Color accent)
    {
        if (_screenLooks.Remove(screen, out var old))
            screen.Resources.MergedDictionaries.Remove(old);
        if (_look is null or { IsDefault: true })
            return;
        var dressed = new ResourceDictionary();
        foreach (var (key, value) in _look.Screen(accent))
            dressed[key] = value;
        _screenLooks[screen] = dressed;
        screen.Resources.MergedDictionaries.Add(dressed);
    }

    // The colour behind the island belongs to the screen on show; the pill takes the colour of what it is saying
    private void ShowBackdrop(IslandState state)
    {
        if (_look is not { } look)
            return;
        if (look.IsDefault)
        {
            LookBackdrop.Background = null;
            foreach (var part in PillParts)
                Dress(part, default);
            return;
        }

        if (state is IslandState.Compact or IslandState.Notification)
        {
            var accent = PillAccent(look, state);
            if (_pillAccent != accent)
            {
                _pillAccent = accent;
                foreach (var part in PillParts)
                    Dress(part, accent);
            }
        }
        var screen = state is IslandState.Compact or IslandState.Notification ? CompactPanel : ScreenFor(state) ?? this;
        var backdrop = (Brush)screen.FindResource("Brush.Backdrop");
        if (!ReferenceEquals(LookBackdrop.Background, backdrop))
            LookBackdrop.Background = backdrop;
    }

    private FrameworkElement[] PillParts => [CompactPanel, PeekPanel, NotificationPanel, SplitBubble];

    private Color PillAccent(IslandStyle look, IslandState state)
    {
        if (state == IslandState.Notification)
            return look.Palette.ActivityAgent;
        return _pillKind switch
        {
            ActivityVisualKind.Download => look.Palette.ActivityDownload,
            ActivityVisualKind.System => look.Palette.ActivitySystem,
            ActivityVisualKind.Neutral when _latestLiveActivity.IsActive => look.Palette.ActivitySystem,
            ActivityVisualKind.Neutral when _settings.MediaIntegrationEnabled && _latestMedia.HasActiveSession => look.Media,
            _ => look.Palette.ActivityAgent
        };
    }

    // Agents and downloads share a screen, each in its own colour
    private void TintAgentScreen(bool downloads)
    {
        if (_agentScreenShowsDownloads == downloads)
            return;
        _agentScreenShowsDownloads = downloads;
        if (_look is { IsDefault: false } look)
            Dress(AgentActivityPanel, downloads ? look.Palette.ActivityDownload : look.Palette.ActivityAgent);
        ShowBackdrop(_stateMachine.CurrentState);
    }

    // Much of a screen is built in code with the colours of that moment, so an open one is built again
    private void RedrawOpenScreen()
    {
        switch (_stateMachine.CurrentState)
        {
            case IslandState.ExpandedHub: UpdateExpandedHubSummaries(); break;
            case IslandState.Media: RenderMediaView(); break;
            case IslandState.Calendar: _ = RefreshCalendarAsync(); break;
            case IslandState.SystemStatus: SampleAndRenderSystemMetrics(); break;
            case IslandState.LiveActivity: RenderLiveActivityView(); break;
            case IslandState.AgentActivity: RenderAgentActivityView(); break;
            case IslandState.Intelligence: RenderIntelligenceView(); break;
            case IslandState.DailyCompanion: DailyCompanionPanel.Render(); break;
            case IslandState.ControlCentre: ControlCentrePanel.Render(); break;
            case IslandState.MiniTools: MiniToolsPanel.Render(); break;
            case IslandState.FileDrop: FileDropPanel.Render(); break;
            case IslandState.StylePicker: RenderStylePicker(); break;
        }
    }

    private void OnOpenStylePickerClicked(object sender, RoutedEventArgs e) => SwitchToState(IslandState.StylePicker);

    private void RenderStylePicker() => StylePicker.Show(_settings, _settings.HomeStyle, CoverColour(), HomeNow());

    /// <summary>Wears a look without saving it; nothing goes back to the chosen one.</summary>
    private void TryStyle(HomeScreenStyle? style)
    {
        if (_tryStyle == style)
            return;
        _tryStyle = style;
        if (!ApplyLook())
            return;
        CapsuleShadow.Opacity = _baseShadowOpacity * Math.Clamp(_animator.CurrentSnapshot.ShadowStrength, 0.0, 1.0);
        UpdateCompactDisplay();
        RedrawOpenScreen();
    }

    private void KeepStyle(HomeScreenStyle style)
    {
        var updated = _settings.Clone();
        updated.HomeStyle = style;
        _tryStyle = null;
        ApplyThemeAndSettings(updated); // at once, so the old look does not flash in between
        _settingsService.Update(updated);
        _stateMachine.TransitionTo(IslandState.ExpandedHub);
    }

    private void OnHomePartPressed(HomePart part)
    {
        switch (part)
        {
            case HomePart.Agents: SwitchToState(IslandState.AgentActivity); break;
            case HomePart.Media: SwitchToState(IslandState.Media); break;
            case HomePart.Calendar: SwitchToState(IslandState.Calendar); break;
            case HomePart.System: SwitchToState(IslandState.SystemStatus); break;
            case HomePart.Focus: SwitchToState(IslandState.LiveActivity); break;
            case HomePart.Focus15: StartFocusMinutes(15); break;
            case HomePart.Focus25: StartFocusMinutes(25); break;
            case HomePart.Companion: SwitchToState(IslandState.DailyCompanion); break;
            case HomePart.Controls: SwitchToState(IslandState.ControlCentre); break;
            case HomePart.FileDrop: SwitchToState(IslandState.FileDrop); break;
            case HomePart.MiniTools: SwitchToState(IslandState.MiniTools); break;
        }
    }

    private HomeFacts HomeNow()
    {
        var now = DateTime.Now;
        var counts = _agentRouter.GetOverviewCounts();
        return new HomeFacts(now.ToString(_settings.Use24HourClock ? "HH:mm" : "h:mm", System.Globalization.CultureInfo.InvariantCulture), now)
        {
            Agents = HubAgentSubtext.Text,
            AgentCount = _settings.AgentIntelligenceEnabled ? counts.WorkingCount + counts.WaitingCount : 0,
            Media = HubMediaSubtext.Text,
            Calendar = HubCalendarSubtext.Text,
            System = $"CPU {_latestMetrics.CpuPercent:0}%, RAM\u00A0{_latestMetrics.RamPercent:0}%",
            Focus = _latestLiveActivity.IsActive ? _latestLiveActivity.FormattedRemaining : null,
            FocusLeft = 1 - _latestLiveActivity.ProgressFraction,
            AgentsOn = HubAgentsBtn.IsEnabled,
            MediaOn = HubMediaBtn.IsEnabled,
            CalendarOn = HubCalendarBtn.IsEnabled,
            SystemOn = HubSystemBtn.IsEnabled
        };
    }

    // A picture of the island as it was lies on top and fades out, then it is gone: nothing keeps running
    private void FadeFromOldLook()
    {
        if (MotionIsOff || !IsLoaded || !IsVisible || _tucked || HostRootGrid.ActualWidth < 1)
            return;
        var dpi = VisualTreeHelper.GetDpi(this);
        LookFade.Visibility = Visibility.Collapsed;
        var picture = new RenderTargetBitmap((int)Math.Ceiling(HostRootGrid.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(HostRootGrid.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        picture.Render(HostRootGrid);
        picture.Freeze();

        LookFade.Source = picture;
        LookFade.Visibility = Visibility.Visible;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(260 / Math.Clamp(_settings.AnimationSpeed, 0.5, 2.0)))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        fade.Completed += (_, _) =>
        {
            if (!ReferenceEquals(LookFade.Source, picture))
                return; // another switch came in between
            LookFade.Visibility = Visibility.Collapsed;
            LookFade.Source = null;
        };
        LookFade.BeginAnimation(OpacityProperty, fade);
    }
}
