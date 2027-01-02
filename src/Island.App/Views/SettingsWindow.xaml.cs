using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Island.App.Services;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly StartupService _startupService;
    private readonly DisplayMonitorService _monitorService;
    private readonly AgentHookInstallerService _hookInstaller;
    private readonly AgentHistoryService _agentHistoryService;
    private readonly AgentEventRouter? _agentRouter;
    private readonly AgentPresenceService _presenceService;
    private readonly NamedPipeAgentBridgeServer? _pipeServer;
    private readonly UnifiedIntelligenceEngine? _intelligence;
    private readonly Dictionary<AgentKind, string> _lastTestMessages = new();
    private readonly Updater? _updater;
    private bool _isLoading;

    public event EventHandler? OpenWallpapersRequested;
    public event EventHandler? PreviewNotificationRequested;
    public event EventHandler? ClearDesktopMemoryRequested;
    public event EventHandler? LaunchOnboardingRequested;

    public SettingsWindow(
        SettingsService settingsService,
        StartupService startupService,
        DisplayMonitorService monitorService,
        AgentHookInstallerService hookInstaller,
        AgentHistoryService agentHistoryService,
        AgentEventRouter? agentRouter = null,
        AgentPresenceService? presenceService = null,
        NamedPipeAgentBridgeServer? pipeServer = null,
        UnifiedIntelligenceEngine? intelligence = null,
        Updater? updater = null)
    {
        _isLoading = true;
        InitializeComponent();
        IslandWindow.HotkeyStatusChanged += OnHotkeyStatusChanged;
        Closed += (_, _) => IslandWindow.HotkeyStatusChanged -= OnHotkeyStatusChanged;
        VersionText.Text = $"ISLAND · {App.VersionLabel}";
        _settingsService = settingsService;
        StylePicker.Chosen += OnStyleChosen;
        Activated += (_, _) => ShowStyles(_settingsService.Current); // it may have been changed on the island
        _startupService = startupService;
        _monitorService = monitorService;
        _hookInstaller = hookInstaller;
        _agentHistoryService = agentHistoryService;
        _agentRouter = agentRouter;
        _presenceService = presenceService ?? new AgentPresenceService();
        _pipeServer = pipeServer;
        _intelligence = intelligence;

        LoadControlsFromSettings(_settingsService.Current);
        RefreshIntegrationsPage();

        _updater = updater;
        if (updater is not null)
        {
            updater.Changed += ShowUpdateState;
            Closed += (_, _) => updater.Changed -= ShowUpdateState;
        }
        ShowUpdateState();
    }

    public void ShowUpdates()
    {
        NavBehaviour.IsChecked = true;
        UpdateLayout();
        UpdateRow.BringIntoView();
    }

    private void ShowUpdateState()
    {
        UpdateStatusText.Text = _updater?.Status ?? string.Empty;
        UpdateButton.IsEnabled = _updater is { Busy: false };
        UpdateButton.Content = _updater?.Available is not { } update ? "Check now"
            : _updater.CanInstall ? $"Update to {update.Version}" : "Open download page";
    }

    private async void OnUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (_updater is null)
            return;
        if (_updater.Available is null)
            await _updater.CheckAsync();
        else if (_updater.CanInstall)
            await _updater.InstallAsync();
        else
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateService.ReleasesPage) { UseShellExecute = true });
    }

    private void LoadControlsFromSettings(AppSettings s)
    {
        _isLoading = true;
        try
        {
            StartWithWindowsCheck.IsChecked = s.StartWithWindows || _startupService.IsEnabled();
            SelectComboByTag(VisibilityModeCombo, s.VisibilityMode.ToString());
            PinIslandCheck.IsChecked = s.IsPinned || s.VisibilityMode == IslandVisibilityMode.AlwaysVisible;
            PersistPinCheck.IsChecked = s.PersistPinState;

            HoverActivationCheck.IsChecked = s.HoverActivationEnabled;
            SelectComboByTag(HoverSensitivityCombo, s.HoverSensitivity.ToString());
            HoverCollapseDelaySlider.Value = s.HoverCollapseDelayMs;
            HoverZoneWidthSlider.Value = s.HoverZoneWidthPx;
            HoverZoneHeightSlider.Value = s.HoverZoneHeightPx;
            HoverHighlightCheck.IsChecked = s.HoverHighlightEnabled;
            PetCheck.IsChecked = s.PetEnabled;
            KeepAgentPillCheck.IsChecked = s.KeepAgentPillVisible;
            WalkingPetCheck.IsChecked = s.WalkingPetEnabled;
            UpdateCheck.IsChecked = s.CheckForUpdates;

            HideFullscreenCheck.IsChecked = s.HideInFullscreen;
            HideGamesCheck.IsChecked = s.HideInGames;
            RestoreFullscreenCheck.IsChecked = s.RestoreAfterFullscreen;
            ClickToExpandCheck.IsChecked = s.ClickToExpandEnabled;
            AutoCollapseCheck.IsChecked = s.AutoCollapseOnOutsideClick;
            LoadHotkeyChoices(s.CommandCentreHotkey);
            Clock24Check.IsChecked = s.Use24HourClock;
            ShowDateCheck.IsChecked = s.ShowDateInCompact;

            var monitors = _monitorService.GetMonitors();
            DisplayCombo.Items.Clear();
            var primaryOption = new ComboBoxItem { Content = "Primary Display (Auto)", Tag = string.Empty };
            DisplayCombo.Items.Add(primaryOption);

            ComboBoxItem selectedMonItem = primaryOption;
            foreach (var mon in monitors)
            {
                var item = new ComboBoxItem { Content = mon.DisplayLabel, Tag = mon.DeviceName };
                DisplayCombo.Items.Add(item);
                if (!string.IsNullOrWhiteSpace(s.SelectedMonitorDeviceName) &&
                    string.Equals(mon.DeviceName, s.SelectedMonitorDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    selectedMonItem = item;
                }
            }
            DisplayCombo.SelectedItem = selectedMonItem;

            SelectComboByTag(ThemeCombo, s.Theme.ToString());
            SelectComboByTag(AccentCombo, s.Accent.ToString());
            SelectComboByTag(AnimIntensityCombo, s.AnimationIntensity.ToString());
            SelectComboByTag(CompactStyleCombo, s.CompactStyle.ToString());
            ShowStyles(s);
            SelectComboByTag(AnchorCombo, s.PositionAnchor.ToString());
            SelectComboByTag(PositionPresetCombo, s.PositionPreset.ToString());

            WidthSlider.Value = s.CompactWidth;
            HeightSlider.Value = s.CompactHeight;
            TopMarginSlider.Value = s.TopMarginPx;
            OffsetSlider.Value = s.HorizontalOffsetPx;
            OpacitySlider.Value = s.Opacity;
            CornerRadiusSlider.Value = s.CornerRadiusScale;

            AnimationsCheck.IsChecked = s.AnimationsEnabled;
            ReducedMotionCheck.IsChecked = s.ReducedMotion;
            AppearanceReducedMotionCheck.IsChecked = s.ReducedMotion;
            AnimSpeedSlider.Value = s.AnimationSpeed;

            MediaCheck.IsChecked = s.MediaIntegrationEnabled;
            CalendarCheck.IsChecked = s.CalendarEnabled;
            SystemCheck.IsChecked = s.SystemMonitorEnabled;
            NotificationsCheck.IsChecked = s.NotificationsEnabled;
            WinNotifBridgeCheck.IsChecked = s.WindowsNotificationsBridgeEnabled;
            NotifDurationSlider.Value = s.NotificationDurationSeconds;

            AgentIntelCheck.IsChecked = s.AgentIntelligenceEnabled;
            AgentNotifyApprovalCheck.IsChecked = s.AgentNotifyOnApproval;
            AgentAnswerCheck.IsChecked = s.AnswerAgentsFromIsland;
            AgentNotifyCompletionCheck.IsChecked = s.AgentNotifyOnCompletion;
            AgentNotifyTestsCheck.IsChecked = s.AgentNotifyOnTests;
            AgentNotifyStartCheck.IsChecked = s.AgentNotifyOnStart;
            AgentNotifyEditCheck.IsChecked = s.AgentNotifyOnFileEdit;
            AgentRetentionSlider.Value = s.AgentHistoryRetentionDays;

            ClipboardMonitorCheck.IsChecked = s.ClipboardMonitoringEnabled;
            ActivityRadarCheck.IsChecked = s.ActivityRadarEnabled;
            AdaptiveContextCheck.IsChecked = s.AdaptiveContextEnabled;
            DesktopMemoryCheck.IsChecked = s.DesktopMemoryEnabled;
            MemoryExcludedFoldersBox.Text = s.DesktopMemoryExcludedFolders;
            WeatherCheck.IsChecked = s.WeatherEnabled;
            SettingsWeatherCityBox.Text = s.WeatherLocationQuery;
            SelectComboByTag(PersonaCombo, s.ActivePersonaId);

            UpdateSliderReadouts();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void OnNavCategoryChecked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;

        PageAppearance.Visibility = NavAppearance.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageBehaviour.Visibility = NavBehaviour.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageAnimations.Visibility = NavAnimations.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageWidgets.Visibility = NavWidgets.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageIntegrations.Visibility = NavIntegrations.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PagePrivacy.Visibility = NavPrivacy.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

        if (NavIntegrations.IsChecked == true)
            RefreshIntegrationsPage();

        CategoryHeaderText.Text = sender switch
        {
            _ when ReferenceEquals(sender, NavBehaviour) => "Behaviour",
            _ when ReferenceEquals(sender, NavAnimations) => "Animations",
            _ when ReferenceEquals(sender, NavWidgets) => "Widgets",
            _ when ReferenceEquals(sender, NavIntegrations) => "Integrations",
            _ when ReferenceEquals(sender, NavPrivacy) => "Privacy",
            _ => "Appearance"
        };
    }

    private void LoadHotkeyChoices(string current)
    {
        HotkeyCombo.Items.Clear();
        // Keep a shortcut that was typed into the settings file by hand
        var choices = CommandHotkey.Choices.Contains(current, StringComparer.OrdinalIgnoreCase)
            ? CommandHotkey.Choices
            : CommandHotkey.Choices.Prepend(current);
        foreach (var choice in choices)
            HotkeyCombo.Items.Add(new ComboBoxItem { Content = choice, Tag = choice });
        SelectComboByTag(HotkeyCombo, current);
        ShowHotkeyStatus();
    }

    private void ShowHotkeyStatus()
    {
        HotkeyStatusText.Text = IslandWindow.IsHotkeyTaken
            ? "Another app uses this one. Pick a different shortcut."
            : "Opens app search and quick commands from anywhere";
        HotkeyStatusText.SetResourceReference(ForegroundProperty, IslandWindow.IsHotkeyTaken ? "Brush.StatusWarning" : "Brush.TextSecondary");
    }

    private void OnHotkeyStatusChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ShowHotkeyStatus);

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0)
            combo.SelectedIndex = 0;
    }

    private void UpdateSliderReadouts()
    {
        WidthValueText.Text = $"{WidthSlider.Value:0}";
        HeightValueText.Text = $"{HeightSlider.Value:0}";
        TopMarginValueText.Text = $"{TopMarginSlider.Value:0}";
        OffsetValueText.Text = $"{OffsetSlider.Value:0}";
        OpacityValueText.Text = $"{OpacitySlider.Value * 100:0}%";
        CornerRadiusValueText.Text = $"{CornerRadiusSlider.Value:0.00}x";
        HoverCollapseDelayText.Text = $"{HoverCollapseDelaySlider.Value:0}ms";
        HoverZoneWidthText.Text = $"{HoverZoneWidthSlider.Value:0}px";
        HoverZoneHeightText.Text = $"{HoverZoneHeightSlider.Value:0}px";
        AnimSpeedValueText.Text = $"{AnimSpeedSlider.Value:0.0}x";
        NotifDurationValueText.Text = $"{NotifDurationSlider.Value:0}s";
        AgentRetentionText.Text = $"{AgentRetentionSlider.Value:0}d";
    }

    private void OnPositionPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || !IsInitialized) return;
        var preset = Enum.TryParse<IslandPositionPreset>(
            (PositionPresetCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var p) ? p : IslandPositionPreset.Standard;

        if (preset != IslandPositionPreset.Custom)
        {
            _isLoading = true;
            TopMarginSlider.Value = VisibilityPolicyService.GetDefaultTopMarginForPreset(preset, (int)TopMarginSlider.Value);
            _isLoading = false;
        }
        PersistFromControls();
    }

    private void OnTopMarginSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading || !IsInitialized) return;
        _isLoading = true;
        int val = (int)TopMarginSlider.Value;
        var inferred = val switch
        {
            2 => IslandPositionPreset.TopEdge,
            10 => IslandPositionPreset.Standard,
            44 => IslandPositionPreset.BelowTabs,
            _ => IslandPositionPreset.Custom
        };
        SelectComboByTag(PositionPresetCombo, inferred.ToString());
        _isLoading = false;
        PersistFromControls();
    }

    private void PersistFromControls()
    {
        if (_isLoading || !IsInitialized) return;
        UpdateSliderReadouts();

        bool startWithWin = StartWithWindowsCheck.IsChecked == true;
        _startupService.SetEnabled(startWithWin);

        var visibilityMode = Enum.TryParse<IslandVisibilityMode>(
            (VisibilityModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var vm) ? vm : IslandVisibilityMode.Automatic;

        var hoverSens = Enum.TryParse<HoverSensitivity>(
            (HoverSensitivityCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var hs) ? hs : HoverSensitivity.Balanced;

        var selectedTheme = Enum.TryParse<IslandThemeId>(
            (ThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var t) ? t : IslandThemeId.ObsidianGlass;

        var selectedAccent = Enum.TryParse<IslandAccentId>(
            (AccentCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var ac) ? ac : IslandAccentId.IceBlue;

        var selectedIntensity = Enum.TryParse<AnimationIntensity>(
            (AnimIntensityCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var ai) ? ai : AnimationIntensity.Balanced;

        var selectedCompactStyle = Enum.TryParse<CompactAppearanceStyle>(
            (CompactStyleCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var cs) ? cs : CompactAppearanceStyle.Ambient;

        var selectedAnchor = Enum.TryParse<IslandPositionAnchor>(
            (AnchorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var a) ? a : IslandPositionAnchor.TopCenter;

        var posPreset = Enum.TryParse<IslandPositionPreset>(
            (PositionPresetCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var pp) ? pp : IslandPositionPreset.Standard;

        var monitorTag = (DisplayCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        bool isPinned = PinIslandCheck.IsChecked == true || visibilityMode == IslandVisibilityMode.AlwaysVisible;

        var updated = _settingsService.Current.Clone();
        updated.StartWithWindows = startWithWin;
        updated.VisibilityMode = visibilityMode;
        updated.IsPinned = isPinned;
        updated.PersistPinState = PersistPinCheck.IsChecked == true;
        updated.AlwaysOnTop = visibilityMode == IslandVisibilityMode.AlwaysVisible || isPinned;
        updated.HoverActivationEnabled = HoverActivationCheck.IsChecked == true;
        updated.HoverSensitivity = hoverSens;
        updated.HoverCollapseDelayMs = (int)HoverCollapseDelaySlider.Value;
        updated.HoverZoneWidthPx = (int)HoverZoneWidthSlider.Value;
        updated.HoverZoneHeightPx = (int)HoverZoneHeightSlider.Value;
        updated.HoverHighlightEnabled = HoverHighlightCheck.IsChecked == true;
        updated.PetEnabled = PetCheck.IsChecked == true;
        updated.KeepAgentPillVisible = KeepAgentPillCheck.IsChecked == true;
        updated.WalkingPetEnabled = WalkingPetCheck.IsChecked == true;
        updated.CheckForUpdates = UpdateCheck.IsChecked == true;
        updated.HideInFullscreen = HideFullscreenCheck.IsChecked == true;
        updated.HideInGames = HideGamesCheck.IsChecked == true;
        updated.RestoreAfterFullscreen = RestoreFullscreenCheck.IsChecked == true;
        updated.GamingModeEnabled = HideGamesCheck.IsChecked == true || HideFullscreenCheck.IsChecked == true;
        updated.ClickToExpandEnabled = ClickToExpandCheck.IsChecked == true;
        updated.AutoCollapseOnOutsideClick = AutoCollapseCheck.IsChecked == true;
        updated.SelectedMonitorDeviceName = monitorTag;
        updated.Theme = selectedTheme;
        updated.Accent = selectedAccent;
        updated.AnimationIntensity = selectedIntensity;
        updated.CompactStyle = selectedCompactStyle;
        updated.PositionAnchor = selectedAnchor;
        updated.PositionPreset = posPreset;
        updated.CompactWidth = WidthSlider.Value;
        updated.CompactHeight = HeightSlider.Value;
        updated.TopMarginPx = (int)TopMarginSlider.Value;
        updated.HorizontalOffsetPx = (int)OffsetSlider.Value;
        if ((HotkeyCombo.SelectedItem as ComboBoxItem)?.Tag is string hotkey)
            updated.CommandCentreHotkey = hotkey;
        updated.Use24HourClock = Clock24Check.IsChecked == true;
        updated.ShowDateInCompact = ShowDateCheck.IsChecked == true && selectedCompactStyle == CompactAppearanceStyle.Ambient;
        updated.Opacity = OpacitySlider.Value;
        updated.CornerRadiusScale = CornerRadiusSlider.Value;
        updated.AnimationsEnabled = AnimationsCheck.IsChecked == true;
        updated.ReducedMotion = ReducedMotionCheck.IsChecked == true;
        updated.AnimationSpeed = AnimSpeedSlider.Value;
        updated.MediaIntegrationEnabled = MediaCheck.IsChecked == true;
        updated.CalendarEnabled = CalendarCheck.IsChecked == true;
        updated.SystemMonitorEnabled = SystemCheck.IsChecked == true;
        updated.NotificationsEnabled = NotificationsCheck.IsChecked == true;
        updated.WindowsNotificationsBridgeEnabled = WinNotifBridgeCheck.IsChecked == true;
        updated.NotificationDurationSeconds = (int)NotifDurationSlider.Value;
        updated.AgentIntelligenceEnabled = AgentIntelCheck.IsChecked == true;
        updated.AgentNotifyOnApproval = AgentNotifyApprovalCheck.IsChecked == true;
        updated.AnswerAgentsFromIsland = AgentAnswerCheck.IsChecked == true;
        updated.AgentNotifyOnCompletion = AgentNotifyCompletionCheck.IsChecked == true;
        updated.AgentNotifyOnTests = AgentNotifyTestsCheck.IsChecked == true;
        updated.AgentNotifyOnStart = AgentNotifyStartCheck.IsChecked == true;
        updated.AgentNotifyOnFileEdit = AgentNotifyEditCheck.IsChecked == true;
        updated.AgentHistoryRetentionDays = (int)AgentRetentionSlider.Value;
        updated.ClipboardMonitoringEnabled = ClipboardMonitorCheck.IsChecked == true;
        updated.ActivityRadarEnabled = ActivityRadarCheck.IsChecked == true;
        updated.AdaptiveContextEnabled = AdaptiveContextCheck.IsChecked == true;
        updated.DesktopMemoryEnabled = DesktopMemoryCheck.IsChecked == true;
        updated.DesktopMemoryExcludedFolders = MemoryExcludedFoldersBox.Text ?? string.Empty;
        updated.WeatherEnabled = WeatherCheck.IsChecked == true;
        updated.WeatherLocationQuery = SettingsWeatherCityBox.Text?.Trim() ?? string.Empty;

        _settingsService.Update(updated);
        Themes.ThemePalette.ForTheme(updated.Theme, updated.Accent, updated.Opacity)
            .ApplyToResourceDictionary(Application.Current.Resources, updated.CornerRadiusScale);
        ShowStyles(updated);
    }

    private void OnAppearanceReducedMotionChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !IsInitialized) return;
        _isLoading = true;
        ReducedMotionCheck.IsChecked = AppearanceReducedMotionCheck.IsChecked == true;
        _isLoading = false;
        PersistFromControls();
    }

    private void OnRestoreAppearanceDefaultsClicked(object sender, RoutedEventArgs e)
    {
        var def = AppSettings.Default;
        var updated = _settingsService.Current.Clone();
        updated.Theme = def.Theme;
        updated.Accent = def.Accent;
        updated.Opacity = def.Opacity;
        updated.CornerRadiusScale = def.CornerRadiusScale;
        updated.AnimationIntensity = def.AnimationIntensity;
        updated.ReducedMotion = def.ReducedMotion;
        updated.AnimationSpeed = def.AnimationSpeed;
        updated.CompactStyle = def.CompactStyle;
        updated.HomeStyle = def.HomeStyle;
        updated.CompactWidth = def.CompactWidth;
        updated.CompactHeight = def.CompactHeight;
        updated.ShowDateInCompact = def.ShowDateInCompact;
        _settingsService.Update(updated);
        Themes.ThemePalette.ForTheme(updated.Theme, updated.Accent, updated.Opacity)
            .ApplyToResourceDictionary(Application.Current.Resources, updated.CornerRadiusScale);
        LoadControlsFromSettings(updated);
    }

    private void OnPersonaSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || _intelligence is null) return;
        if (PersonaCombo.SelectedItem is ComboBoxItem cbi && cbi.Tag is string pid)
        {
            if (string.Equals(pid, _settingsService.Current.ActivePersonaId, StringComparison.OrdinalIgnoreCase)) return;
            if (!Confirm("Switching workspace changes the theme and turns some features on or off. Switch?"))
            {
                _isLoading = true;
                SelectComboByTag(PersonaCombo, _settingsService.Current.ActivePersonaId);
                _isLoading = false;
                return;
            }
            var copy = _settingsService.Current.Clone();
            _intelligence.Personas.ApplyPersonaToSettings(pid, copy);
            _settingsService.Update(copy);
            LoadControlsFromSettings(copy);
        }
    }

    private void OnLaunchOnboardingClicked(object sender, RoutedEventArgs e)
        => LaunchOnboardingRequested?.Invoke(this, EventArgs.Empty);

    private void OnExportDataClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            string dl = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string outPath = System.IO.Path.Combine(dl, $"ISLAND-Export-{DateTime.Now:yyyyMMdd-HHmm}.json");
            var payload = new
            {
                ExportedUtc = DateTimeOffset.UtcNow,
                Settings = _settingsService.Current,
                Tasks = _intelligence?.Companion.QueryTasks(includeCompleted: true),
                Notes = _intelligence?.Companion.QueryNotes(),
                Reminders = _intelligence?.Companion.GetReminders(includeCompleted: true)
            };
            var json = System.Text.Json.JsonSerializer.Serialize(payload, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            System.IO.File.WriteAllText(outPath, json);
            MessageBox.Show($"Exported local ISLAND data to:\n{outPath}", "ISLAND Privacy Export", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Export failed: {ex.Message}", "ISLAND Export", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnAnySettingChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading || !IsInitialized) return;
        if (ReferenceEquals(sender, ReducedMotionCheck))
        {
            _isLoading = true;
            AppearanceReducedMotionCheck.IsChecked = ReducedMotionCheck.IsChecked == true;
            _isLoading = false;
        }
        PersistFromControls();
    }
    private void OnTextSettingChanged(object sender, TextChangedEventArgs e) => PersistSoon();
    private void OnClearDesktopMemoryClicked(object sender, RoutedEventArgs e)
    {
        if (Confirm("Clear all desktop memory? This can't be undone."))
            ClearDesktopMemoryRequested?.Invoke(this, EventArgs.Empty);
    }
    private void ShowStyles(AppSettings settings)
        => StylePicker.Show(settings, settings.HomeStyle, new Controls.HomeFacts(DateTime.Now.ToString(settings.Use24HourClock ? "HH:mm" : "h:mm"), DateTime.Now));

    private void OnStyleChosen(HomeScreenStyle style)
    {
        FlushPendingSettings();
        var updated = _settingsService.Current.Clone();
        updated.HomeStyle = style;
        _settingsService.Update(updated);
        ShowStyles(updated);
    }

    private void OnComboSelectionChanged(object sender, SelectionChangedEventArgs e) => PersistFromControls();
    private void OnSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => PersistSoon();

    private System.Windows.Threading.DispatcherTimer? _persistDelay;

    // Typing and slider dragging fire on every step, so save once they pause.
    private void PersistSoon()
    {
        if (_isLoading || !IsInitialized) return;
        if (_persistDelay is null)
        {
            _persistDelay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _persistDelay.Tick += (_, _) => FlushPendingSettings();
            Closing += (_, _) => FlushPendingSettings();
            IsVisibleChanged += (_, _) => { if (!IsVisible) FlushPendingSettings(); };
        }
        _persistDelay.Stop();
        _persistDelay.Start();
    }

    private void FlushPendingSettings()
    {
        if (_persistDelay is not { IsEnabled: true }) return;
        _persistDelay.Stop();
        PersistFromControls();
    }

    private bool Confirm(string question)
        => MessageBox.Show(this, question, "ISLAND", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void OnResetClicked(object sender, RoutedEventArgs e)
    {
        if (!Confirm("Reset every setting to its default and turn off start with Windows?"))
            return;
        _persistDelay?.Stop();
        _startupService.SetEnabled(false);
        var defaults = _settingsService.ResetToDefaults();
        LoadControlsFromSettings(defaults);
    }

    private void OnWallpapersClicked(object sender, RoutedEventArgs e)
        => OpenWallpapersRequested?.Invoke(this, EventArgs.Empty);

    private void OnPreviewNotificationClicked(object sender, RoutedEventArgs e)
        => PreviewNotificationRequested?.Invoke(this, EventArgs.Empty);

    private void RefreshIntegrationsPage()
    {
        IntegrationsProvidersPanel.Children.Clear();
        var runningProcesses = _presenceService.Refresh();
        _agentRouter?.SyncProcessPresence(runningProcesses);
        var sessions = _agentRouter?.GetSessionsSnapshot();
        var statuses = _hookInstaller.InspectStatus(sessions);
        var diagnostics = _agentRouter is not null
            ? _hookInstaller.InspectPipelineDiagnostics(runningProcesses, _agentRouter, _pipeServer)
            : Array.Empty<AgentPipelineDiagnostics>();
        var currentSettings = _settingsService.Current;

        foreach (var status in statuses)
        {
            var diag = diagnostics.FirstOrDefault(d => d.Provider == status.Agent);

            var card = new Border
            {
                Style = (Style)FindResource("AuroraSurfaceCardStyle"),
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var stack = new StackPanel();

            // Header Row: Honest status pill (ONLY green when genuine real hook events have arrived!)
            var top = new Grid();
            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            bool realHookVerified = IsConnected(status, diag, currentSettings.ChatGptBrowserBridgeEnabled);
            bool procRunning = diag?.ApplicationProcessDetected ?? false;
            bool configBroken = status.Agent != AgentKind.ChatGPT && diag is { HookConfigFound: true, HookConfigValid: false };

            var dotColor = realHookVerified
                ? System.Windows.Media.Color.FromRgb(111, 207, 133)
                : (configBroken
                    ? System.Windows.Media.Color.FromRgb(229, 115, 115)
                    : (status.HooksConnected || procRunning
                        ? System.Windows.Media.Color.FromRgb(232, 184, 109)
                        : System.Windows.Media.Color.FromRgb(140, 146, 158)));

            titleStack.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new System.Windows.Media.SolidColorBrush(dotColor),
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = status.DisplayName,
                Style = (Style)Application.Current.Resources["Type.Headline"],
                FontSize = 14
            });

            string pillLabel = realHookVerified
                ? "Connected"
                : configBroken
                    ? "Needs repair"
                    : status.Agent == AgentKind.ChatGPT
                        ? (currentSettings.ChatGptBrowserBridgeEnabled ? "Waiting for ChatGPT" : "Browser link off")
                        : (status.HooksConnected
                            ? "Waiting for first task"
                            : (status.CliInstalled || procRunning ? "Not connected" : "Not installed"));

            var statusPill = new Border
            {
                Background = (System.Windows.Media.Brush)Application.Current.Resources["Brush.ElevatedCard"],
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(10, 3, 10, 3),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = pillLabel,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new System.Windows.Media.SolidColorBrush(dotColor)
                }
            };

            top.Children.Add(titleStack);
            top.Children.Add(statusPill);
            stack.Children.Add(top);

            StackPanel? technical = null;
            if (diag is not null)
            {
                int technicalStart = stack.Children.Count;
                stack.Children.Add(new TextBlock
                {
                    Text = $"App: {diag.ProcessSummary}",
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    Margin = new Thickness(0, 6, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });

                string lastReal = diag.LastRealEventUtc.HasValue ? $"{diag.LastRealEventUtc.Value.LocalDateTime:MMM d} {ClockFormat.Long(diag.LastRealEventUtc.Value.LocalDateTime)}" : "Never";
                string lastPing = diag.LastPingUtc.HasValue ? ClockFormat.Long(diag.LastPingUtc.Value.LocalDateTime) : "None";
                stack.Children.Add(new TextBlock
                {
                    Text = $"Last activity: {lastReal}   ·   Last test: {lastPing}   ·   Active tasks: {status.ActiveSessionCount}" + (configBroken ? $"\nProblem: {diag.FailureReason}" : string.Empty),
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    Margin = new Thickness(0, 2, 0, 0)
                });

                // 11-Stage Live Pipeline Breakdown Pills
                var stageWrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 4) };
                (string Name, bool Ok)[] stages =
                {
                    ("1.Process", diag.ApplicationProcessDetected),
                    ("2.Identity", diag.ProcessIdentityResolved),
                    ("3.Workspace", diag.WorkspaceIdentified),
                    ("4.HookFile", diag.HookConfigFound),
                    ("5.Valid", diag.HookConfigValid),
                    ("6.Fired", diag.HookActuallyFired),
                    ("7.Bridge", diag.BridgeReceivedEvent),
                    ("8.Parsed", diag.EventDeserialized),
                    ("9.Routed", diag.EventRouted),
                    ("10.Session", diag.SessionCreatedOrUpdated),
                    ("11.UI", diag.SessionReachedUi)
                };
                foreach (var (sName, ok) in stages)
                {
                    stageWrap.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Background = (System.Windows.Media.Brush)Application.Current.Resources["Brush.ControlFill"],
                        Padding = new Thickness(6, 2, 6, 2),
                        Margin = new Thickness(0, 0, 4, 4),
                        Child = new TextBlock
                        {
                            Text = (ok ? "✓ " : "· ") + sName,
                            FontSize = 10,
                            Foreground = ok
                                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(111, 207, 133))
                                : (System.Windows.Media.Brush)Application.Current.Resources["Brush.TextMuted"]
                        }
                    });
                }
                // The step-by-step checks are only useful when something is wrong, so they sit behind a toggle
                technical = new StackPanel { Visibility = Visibility.Collapsed };
                while (stack.Children.Count > technicalStart)
                {
                    var child = stack.Children[technicalStart];
                    stack.Children.RemoveAt(technicalStart);
                    technical.Children.Add(child);
                }
                technical.Children.Add(stageWrap);
                var detailsToggle = new Button
                {
                    Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                    Padding = new Thickness(9, 2, 9, 2),
                    Margin = new Thickness(0, 6, 0, 4),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Content = "Show details"
                };
                detailsToggle.Click += (_, _) =>
                {
                    bool show = technical!.Visibility != Visibility.Visible;
                    technical.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    detailsToggle.Content = show ? "Hide details" : "Show details";
                };
                stack.Children.Add(detailsToggle);
                stack.Children.Add(technical);

                string failureLine = _lastTestMessages.TryGetValue(status.Agent, out var customTest)
                    ? customTest
                    : configBroken
                        ? "The connection stopped working. Click Repair to fix it."
                        : (!string.IsNullOrWhiteSpace(diag.FailureReason)
                            ? diag.FailureReason
                            : status.SetupRequirement);

                stack.Children.Add(new TextBlock
                {
                    Text = failureLine,
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    Foreground = configBroken
                        ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(229, 115, 115))
                        : (System.Windows.Media.Brush)Application.Current.Resources["Brush.TextMuted"],
                    Margin = new Thickness(0, 2, 0, 8),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                stack.Children.Add(new TextBlock
                {
                    Text = status.SetupRequirement,
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    Margin = new Thickness(0, 6, 0, 8),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            // Actions + Provider Toggles Row (WrapPanel prevents horizontal clipping when Reconnect is shown)
            var controlsWrap = new System.Windows.Controls.WrapPanel { VerticalAlignment = VerticalAlignment.Center };

            if (status.Agent != AgentKind.ChatGPT)
            {
                var connectBtn = new Button
                {
                    Style = (Style)FindResource("SecondaryGlassButtonStyle"),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 0, 6, 6),
                    Content = status.HooksConnected ? "Disconnect" : (configBroken ? "Repair" : "Connect")
                };
                connectBtn.Click += (_, _) => ToggleProviderConnection(status.Agent, status.HooksConnected);
                controlsWrap.Children.Add(connectBtn);

                if (status.HooksConnected || configBroken)
                {
                    var reconnectBtn = new Button
                    {
                        Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                        Padding = new Thickness(10, 5, 10, 5),
                        Margin = new Thickness(0, 0, 6, 6),
                        Content = "Reconnect"
                    };
                    reconnectBtn.Click += (_, _) =>
                    {
                        _lastTestMessages[status.Agent] = InstallProvider(status.Agent)
                            ? "Reconnected."
                            : CouldNotConnect;
                        RefreshIntegrationsPage();
                    };
                    controlsWrap.Children.Add(reconnectBtn);
                }
            }
            else
            {
                bool bridgeOn = currentSettings.ChatGptBrowserBridgeEnabled;
                bool listening = _intelligence?.ChatGptBridge.IsListening == true;
                string bridgeStatus = bridgeOn
                    ? (listening ? "Browser link: on." : "Browser link: could not start. Another app may be in the way.")
                    : "Browser link: off.";

                stack.Children.Add(new TextBlock
                {
                    Text = $"{bridgeStatus} It shows when chatgpt.com is replying and needs the browser extension. It never sends or saves your prompts.",
                    Style = (Style)Application.Current.Resources["Type.Caption"],
                    Foreground = (System.Windows.Media.Brush)Application.Current.Resources["Brush.TextSecondary"],
                    Margin = new Thickness(0, 2, 0, 6),
                    TextWrapping = TextWrapping.Wrap
                });

                var bridgeBtn = new Button
                {
                    Style = (Style)FindResource("SecondaryGlassButtonStyle"),
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 0, 6, 6),
                    Content = bridgeOn ? "Turn off browser link" : "Turn on browser link"
                };
                bridgeBtn.Click += (_, _) =>
                {
                    var c = _settingsService.Current.Clone();
                    c.ChatGptBrowserBridgeEnabled = !c.ChatGptBrowserBridgeEnabled;
                    _settingsService.Update(c);
                    _lastTestMessages[AgentKind.ChatGPT] = c.ChatGptBrowserBridgeEnabled
                        ? "Browser link turned on. Add the extension from the folder below if you haven't yet."
                        : "Browser link turned off.";
                    RefreshIntegrationsPage();
                };
                controlsWrap.Children.Add(bridgeBtn);

                var extFolderBtn = new Button
                {
                    Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                    Padding = new Thickness(9, 5, 9, 5),
                    Margin = new Thickness(0, 0, 6, 6),
                    Content = "Extension folder"
                };
                extFolderBtn.Click += (_, _) =>
                {
                    string extPath = System.IO.Path.Combine(AppContext.BaseDirectory, "extensions", "island-chatgpt-bridge");
                    if (!System.IO.Directory.Exists(extPath))
                        extPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "extensions", "island-chatgpt-bridge"));
                    if (System.IO.Directory.Exists(extPath))
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{extPath}\"") { UseShellExecute = true });
                    else
                        _lastTestMessages[AgentKind.ChatGPT] = "Extension folder not found on disk.";
                };
                controlsWrap.Children.Add(extFolderBtn);
            }

            var testBtn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Content = "Test connection"
            };
            testBtn.Click += async (_, _) =>
            {
                if (status.Agent == AgentKind.ChatGPT && _intelligence is not null)
                {
                    var (_, bridgeMsg) = await _intelligence.ChatGptBridge.TestSelfLoopbackAsync();
                    _lastTestMessages[AgentKind.ChatGPT] = bridgeMsg;
                    await Dispatcher.InvokeAsync(RefreshIntegrationsPage, System.Windows.Threading.DispatcherPriority.Background);
                    return;
                }

                var (_, msg) = _hookInstaller.TestProviderBridge(status.Agent, sendSyntheticPipelineTest: false);
                _lastTestMessages[status.Agent] = msg;
                await Dispatcher.InvokeAsync(RefreshIntegrationsPage, System.Windows.Threading.DispatcherPriority.Background);
            };

            var synthBtn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Content = "Send test event"
            };
            synthBtn.Click += (_, _) =>
            {
                var (_, msg) = _hookInstaller.TestProviderBridge(status.Agent, sendSyntheticPipelineTest: true);
                _lastTestMessages[status.Agent] = msg;
                Dispatcher.BeginInvoke(RefreshIntegrationsPage, System.Windows.Threading.DispatcherPriority.Background);
            };
            if (technical is null)
            {
                controlsWrap.Children.Add(testBtn);
                controlsWrap.Children.Add(synthBtn);
            }
            else
            {
                var tests = new WrapPanel();
                tests.Children.Add(testBtn);
                tests.Children.Add(synthBtn);
                technical.Children.Add(tests);
            }

            bool monOn = currentSettings.IsProviderEnabled(status.Agent);
            bool notifOn = currentSettings.IsProviderNotificationEnabled(status.Agent);

            var monitorBtn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Content = monOn ? "Monitor: On" : "Monitor: Off",
                Foreground = monOn
                    ? (System.Windows.Media.Brush)Application.Current.Resources["Brush.TextPrimary"]
                    : (System.Windows.Media.Brush)Application.Current.Resources["Brush.TextMuted"]
            };
            monitorBtn.Click += (_, _) =>
            {
                SetProviderEnabled(status.Agent, !currentSettings.IsProviderEnabled(status.Agent));
                RefreshIntegrationsPage();
            };

            var notifyBtn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 6),
                Content = notifOn ? "Alerts: On" : "Alerts: Off",
                Foreground = notifOn
                    ? (System.Windows.Media.Brush)Application.Current.Resources["Brush.TextPrimary"]
                    : (System.Windows.Media.Brush)Application.Current.Resources["Brush.TextMuted"]
            };
            notifyBtn.Click += (_, _) =>
            {
                SetProviderNotify(status.Agent, !currentSettings.IsProviderNotificationEnabled(status.Agent));
                RefreshIntegrationsPage();
            };

            controlsWrap.Children.Add(monitorBtn);
            controlsWrap.Children.Add(notifyBtn);
            stack.Children.Add(controlsWrap);

            card.Child = stack;
            IntegrationsProvidersPanel.Children.Add(card);
        }
    }

    private void ToggleProviderConnection(AgentKind kind, bool currentlyConnected)
    {
        if (currentlyConnected)
        {
            switch (kind)
            {
                case AgentKind.ClaudeCode: _hookInstaller.UninstallClaudeCodeHooks(); break;
                case AgentKind.OpenAICodex: _hookInstaller.UninstallCodexHooks(); break;
                case AgentKind.Antigravity: _hookInstaller.UninstallAntigravityHooks(); break;
            }
            _lastTestMessages[kind] = "Disconnected.";
        }
        else
        {
            _lastTestMessages[kind] = InstallProvider(kind)
                ? "Connected. Start an agent task to check it."
                : CouldNotConnect;
        }
        RefreshIntegrationsPage();
    }

    // An old task proves nothing once the setup is broken, removed or switched off
    internal static bool IsConnected(AgentIntegrationStatus status, AgentPipelineDiagnostics? diag, bool browserLinkOn)
        => (diag?.HookActuallyFired ?? status.ConnectionVerified)
           && (status.Agent == AgentKind.ChatGPT ? browserLinkOn : diag is null || diag is { HookConfigFound: true, HookConfigValid: true });

    private const string CouldNotConnect = "Couldn't connect. Its settings file may be locked or broken.";

    private bool InstallProvider(AgentKind kind) => kind switch
    {
        AgentKind.ClaudeCode => _hookInstaller.InstallClaudeCodeHooks(),
        AgentKind.OpenAICodex => _hookInstaller.InstallCodexHooks(),
        AgentKind.Antigravity => _hookInstaller.InstallAntigravityHooks(),
        _ => false
    };

    private void OnRefreshIntegrationsClicked(object sender, RoutedEventArgs e)
    {
        _lastTestMessages.Clear();
        RefreshIntegrationsPage();
    }

    private void OnConnectAllProvidersClicked(object sender, RoutedEventArgs e)
    {
        foreach (var kind in new[] { AgentKind.ClaudeCode, AgentKind.OpenAICodex, AgentKind.Antigravity })
            _lastTestMessages[kind] = InstallProvider(kind) ? "Connected." : CouldNotConnect;
        RefreshIntegrationsPage();
    }

    private void SetProviderEnabled(AgentKind kind, bool enabled)
    {
        var updated = _settingsService.Current.Clone();
        switch (kind)
        {
            case AgentKind.ClaudeCode: updated.AgentEnableClaudeCode = enabled; break;
            case AgentKind.OpenAICodex: updated.AgentEnableCodex = enabled; break;
            case AgentKind.Antigravity: updated.AgentEnableAntigravity = enabled; break;
            case AgentKind.ChatGPT: updated.AgentEnableChatGPT = enabled; break;
        }
        _settingsService.Update(updated);
    }

    private void SetProviderNotify(AgentKind kind, bool enabled)
    {
        var updated = _settingsService.Current.Clone();
        switch (kind)
        {
            case AgentKind.ClaudeCode: updated.AgentNotifyClaudeCode = enabled; break;
            case AgentKind.OpenAICodex: updated.AgentNotifyCodex = enabled; break;
            case AgentKind.Antigravity: updated.AgentNotifyAntigravity = enabled; break;
            case AgentKind.ChatGPT: updated.AgentNotifyChatGPT = enabled; break;
        }
        _settingsService.Update(updated);
    }

    private void OnClearAgentHistoryClicked(object sender, RoutedEventArgs e)
    {
        if (Confirm("Clear all agent history? This can't be undone."))
            _agentHistoryService.ClearHistory();
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
