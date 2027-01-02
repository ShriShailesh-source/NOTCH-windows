using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Island.Core.Intelligence;
using Island.Core.Services;
using Island.Core.SystemControl;

namespace Island.App.Controls;

public partial class ControlCentreView : UserControl
{
    private UnifiedIntelligenceEngine? _engine;
    private SettingsService? _settingsService;
    private bool _suppressEvents;
    private int _audioTurn;
    private int _brightnessTurn;
    private readonly Services.LatestOnly _volume = new();

    public event EventHandler? BackRequested;
    public event EventHandler? CollapseRequested;

    public ControlCentreView()
    {
        InitializeComponent();
        NetworkTab.IsVisibleChanged += (_, _) => WatchInternet();
    }

    public void Initialize(UnifiedIntelligenceEngine engine, SettingsService settingsService)
    {
        _engine = engine;
        _settingsService = settingsService;
    }

    public void SelectTab(string tab)
    {
        AudioTab.Visibility = tab == "audio" ? Visibility.Visible : Visibility.Collapsed;
        NetworkTab.Visibility = tab == "network" ? Visibility.Visible : Visibility.Collapsed;
        ShortcutsTab.Visibility = tab == "shortcuts" ? Visibility.Visible : Visibility.Collapsed;
        HighlightTabs();
        Render();
    }

    public void Render()
    {
        if (_engine is null || _settingsService is null) return;
        HighlightTabs();

        if (AudioTab.Visibility == Visibility.Visible) RenderAudio();
        else if (NetworkTab.Visibility == Visibility.Visible) RenderNetwork();
        else RenderShortcuts();
    }

    // Asking Windows about sound takes up to a third of a second, so it never happens while drawing
    private async void RenderAudio()
    {
        int turn = ++_audioTurn;
        var audio = _engine!.Audio;
        var snap = await Task.Run(audio.GetSnapshot);
        if (turn == _audioTurn)
            ShowAudio(snap);
    }

    private async void ChangeAudio(Action<AudioControlService> change)
    {
        if (_engine is null) return;
        var audio = _engine.Audio;
        await Task.Run(() => change(audio));
        RenderAudio();
    }

    private void ShowAudio(AudioStateSnapshot snap)
    {
        _suppressEvents = true;
        try
        {
            MasterVolSlider.IsEnabled = snap.IsAvailable;
            MasterVolSlider.Value = snap.MasterVolumePercent;
            MasterVolValueText.Text = snap.IsAvailable
                ? (snap.IsMasterMuted ? "Muted" : $"{snap.MasterVolumePercent}%")
                : "Unavailable";
            MasterMuteBtn.Content = snap.IsMasterMuted ? "Unmute" : "Mute";
            MicMuteBtn.IsEnabled = snap.HasMicrophone;
            MicMuteBtn.Content = snap.IsMicrophoneMuted ? "Unmute mic" : "Mute mic";
            MicStatusText.Text = snap.HasMicrophone
                ? (snap.IsMicrophoneMuted ? "Microphone · Muted"
                    : snap.MicrophoneInputLevel.HasValue ? $"Microphone · On · Level {snap.MicrophoneInputLevel.Value:P0}" : "Microphone · On")
                : "No Microphone Detected";
            AudioStatusBanner.Text = snap.StatusNote;
            // Only worth showing when something is wrong
            AudioStatusBanner.Visibility = snap.StatusNote == "Windows Core Audio Active" ? Visibility.Collapsed : Visibility.Visible;

            OutputDeviceCombo.Items.Clear();
            AudioEndpointInfo? selected = null;
            foreach (var dev in snap.OutputDevices)
            {
                var item = new ComboBoxItem { Content = dev.FriendlyName, Tag = dev.DeviceId };
                OutputDeviceCombo.Items.Add(item);
                if (dev.IsDefault)
                {
                    OutputDeviceCombo.SelectedItem = item;
                    selected = dev;
                }
            }
            if (selected is null && OutputDeviceCombo.Items.Count > 0)
                OutputDeviceCombo.SelectedIndex = 0;
        }
        finally
        {
            _suppressEvents = false;
        }

        AppSessionsListPanel.Children.Clear();
        if (snap.AppSessions.Count == 0)
        {
            AppSessionsListPanel.Children.Add(new TextBlock
            {
                Text = "No active application audio streams right now.",
                Style = (Style)FindResource("Type.Caption"),
                Margin = new Thickness(4, 12, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        var nameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in snap.AppSessions.Take(6))
        {
            nameCounts.TryGetValue(app.DisplayName, out int seen);
            nameCounts[app.DisplayName] = ++seen;
            string label = seen > 1 ? $"{app.DisplayName} ({seen})" : app.DisplayName;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });

            // The app's first letter in a circle
            var badge = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Left };
            badge.SetResourceReference(Border.BackgroundProperty, "Brush.ControlFill");
            badge.Child = new TextBlock
            {
                Text = label[..1].ToUpperInvariant(),
                Style = (Style)FindResource("Type.Headline"),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            g.Children.Add(badge);

            var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            middle.Children.Add(new TextBlock
            {
                Text = label,
                ToolTip = label,
                Style = (Style)FindResource("Type.Body"),
                FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = app.IsMuted ? 0.5 : 1.0
            });
            var s = new Slider { Minimum = 0, Maximum = 100, Value = app.VolumePercent, Height = 20, Opacity = app.IsMuted ? 0.4 : 1.0 };
            string sid = app.SessionIdentifier;
            var audio = _engine!.Audio;
            s.ValueChanged += (_, e) =>
            {
                int pct = (int)Math.Round(e.NewValue);
                _volume.Post(() => audio.SetAppVolume(sid, pct));
            };
            middle.Children.Add(s);
            Grid.SetColumn(middle, 1);
            g.Children.Add(middle);

            var icon = new System.Windows.Shapes.Path
            {
                Width = 13,
                Height = 13,
                Stretch = Stretch.Uniform,
                Data = Geometry.Parse(app.IsMuted
                    ? "M3,9V15H7L12,20V4L7,9H3M16.5,9L15,10.5L16.5,12L15,13.5L16.5,15L18,13.5L19.5,15L21,13.5L19.5,12L21,10.5L19.5,9L18,10.5L16.5,9Z"
                    : "M3,9V15H7L12,20V4L7,9H3M16.5,12C16.5,10.23 15.5,8.71 14,7.97V16C15.5,15.29 16.5,13.76 16.5,12Z")
            };
            icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, app.IsMuted ? "Brush.TextMuted" : "Brush.TextPrimary");
            var mb = new Button
            {
                Style = (Style)FindResource("IslandIconButtonStyle"),
                Width = 30,
                Height = 30,
                HorizontalAlignment = HorizontalAlignment.Right,
                Content = icon,
                ToolTip = app.IsMuted ? "Unmute" : "Mute"
            };
            System.Windows.Automation.AutomationProperties.SetName(mb, $"{(app.IsMuted ? "Unmute" : "Mute")} {label}");
            bool nextMute = !app.IsMuted;
            mb.Click += (_, _) => ChangeAudio(a => a.SetAppMute(sid, nextMute));
            Grid.SetColumn(mb, 2);
            g.Children.Add(mb);

            var row = new Border { Padding = new Thickness(0, 5, 0, 5), Child = g };
            if (AppSessionsListPanel.Children.Count > 0)
            {
                row.BorderThickness = new Thickness(0, 1, 0, 0);
                row.SetResourceReference(Border.BorderBrushProperty, "Brush.ControlFill");
            }
            AppSessionsListPanel.Children.Add(row);
        }
    }

    private System.Windows.Threading.DispatcherTimer? _networkTimer;

    // Keeps the speed reading moving while the Network tab is on screen
    private void WatchNetwork()
    {
        if (_networkTimer is null)
        {
            _networkTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _networkTimer.Tick += (_, _) =>
            {
                if (IsVisible && NetworkTab.Visibility == Visibility.Visible) RenderNetwork();
                else _networkTimer.Stop();
            };
        }
        if (!_networkTimer.IsEnabled) _networkTimer.Start();
    }

    // Big numbers read better in MB/s once the speed passes a thousand
    private static void ShowSpeed(TextBlock value, TextBlock unit, double kbps)
    {
        bool big = kbps >= 1024;
        value.Text = big ? $"{kbps / 1024:F1}" : $"{kbps:F0}";
        unit.Text = big ? "MB/s" : "KB/s";
    }

    private async void RenderNetwork()
    {
        WatchNetwork();
        var engine = _engine!;
        var net = await Task.Run(() => engine.Network.SamplePrimaryAdapter());
        NetAdapterText.Text = net.AdapterName;
        ShowSpeed(NetDownText, NetDownTextUnit, net.DownloadKBps);
        ShowSpeed(NetUpText, NetUpTextUnit, net.UploadKBps);
        NetSpeedText.Text = $"Link speed {net.LinkSpeedMbps} Mbps";
        NetWifiText.Text = !string.IsNullOrWhiteSpace(net.WifiSsid)
            ? $"Wi-Fi: {net.WifiSsid}"
            : $"{net.InterfaceType} interface";
        NetSignalText.Text = $"Signal to hotspot/router: {net.WifiSignalPercent}%";
        NetSignalText.Visibility = net.WifiSignalPercent.HasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>How the internet is checked and how often; tests put their own in.</summary>
    internal Func<CancellationToken, Task<InternetCheckResult>>? CheckInternet { get; set; }
    internal TimeSpan InternetCheckEvery { get; set; } = TimeSpan.FromSeconds(15);

    private CancellationTokenSource? _internetWatch;

    // Checks at once and then every 15 seconds, only while the Network tab is on screen
    private async void WatchInternet()
    {
        _internetWatch?.Cancel();
        _internetWatch = null;
        if (!NetworkTab.IsVisible) return;

        var watch = _internetWatch = new CancellationTokenSource();
        ShowInternet(null);
        var check = CheckInternet ??= new InternetCheckService().CheckAsync;
        try
        {
            while (true)
            {
                var next = Task.Delay(InternetCheckEvery, watch.Token);
                var result = await check(watch.Token);
                if (watch.IsCancellationRequested) return;
                ShowInternet(result);
                await next;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ShowInternet(InternetCheckResult? result)
    {
        NetQualityText.Text = result?.Badge ?? "Checking…";
        NetQualityText.SetResourceReference(TextBlock.ForegroundProperty, result?.Quality switch
        {
            InternetQuality.Good => "Brush.StatusSuccess",
            InternetQuality.Slow => "Brush.StatusWarning",
            InternetQuality.NoInternet => "Brush.StatusError",
            _ => "Brush.TextSecondary"
        });
        NetLatencyText.Text = result is null ? "Checking…" : $"{result.Detail} · {ClockFormat.Long(result.MeasuredUtc.LocalDateTime)}";
    }

    private async void RenderBrightness()
    {
        int turn = ++_brightnessTurn;
        var controls = _engine!.QuickControls;
        var b = await Task.Run(controls.GetBrightness);
        if (turn != _brightnessTurn || _pendingBrightness is not null || _applyingBrightness)
            return;
        _suppressEvents = true;
        try
        {
            BrightnessSlider.IsEnabled = b.IsSupported;
            if (b.Percent.HasValue) BrightnessSlider.Value = b.Percent.Value;
            BrightnessValueText.Text = b.IsSupported ? $"{b.Percent}%" : "N/A";
            BrightnessNoteText.Text = b.IsSupported ? "Internal display backlight" : b.StatusNote;
        }
        finally
        {
            _suppressEvents = false;
        }
    }

    private void RenderShortcuts()
    {
        RenderBrightness();
        PersonaWrapPanel.Children.Clear();
        var activeId = _settingsService!.Current.ActivePersonaId;
        foreach (var p in _engine!.Personas.GetAllPersonas())
        {
            bool active = string.Equals(p.PersonaId, activeId, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Style = (Style)FindResource("PillTabButtonStyle"),
                Content = p.Name,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 5, 5),
                Background = (Brush)FindResource(active ? "Brush.ElevatedCard" : "Brush.ControlFill"),
                Foreground = (Brush)FindResource(active ? "Brush.AccentPrimary" : "Brush.TextSecondary")
            };
            string pid = p.PersonaId;
            btn.Click += (_, _) =>
            {
                if (Island.App.Services.Dialogs.Show(this, "Switching workspace changes the theme and turns some features on or off. Switch?",
                        "ISLAND", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                var copy = _settingsService.Current.Clone();
                _engine.Personas.ApplyPersonaToSettings(pid, copy);
                _settingsService.Update(copy);
                RenderShortcuts();
            };
            PersonaWrapPanel.Children.Add(btn);
        }

        QuickControlsWrap.Children.Clear();
        (string Key, string Label, string Icon)[] actions =
        {
            ("display", "Display", "M21,16H3V4H21M21,2H3C1.89,2 1,2.89 1,4V16A2,2 0 0,0 3,18H10V20H8V22H16V20H14V18H21A2,2 0 0,0 23,16V4C23,2.89 22.1,2 21,2Z"),
            ("sound", "Sound", "M3,9V15H7L12,20V4L7,9H3M16.5,12C16.5,10.23 15.5,8.71 14,7.97V16C15.5,15.29 16.5,13.76 16.5,12M14,3.23V5.29C16.89,6.15 19,8.83 19,12C19,15.17 16.89,17.84 14,18.7V20.77C18,19.86 21,16.28 21,12C21,7.72 18,4.14 14,3.23Z"),
            ("bluetooth", "Bluetooth", "M14.88,16.29L13,18.17V14.41M13,5.83L14.88,7.71L13,9.58M17.71,7.71L12,2H11V9.58L6.41,5L5,6.41L10.59,12L5,17.58L6.41,19L11,14.41V22H12L17.71,16.29L13.41,12L17.71,7.71Z"),
            ("wifi", "Wi-Fi", "M12,21L15.6,16.2C14.6,15.45 13.35,15 12,15C10.65,15 9.4,15.45 8.4,16.2L12,21M12,3C7.95,3 4.21,4.34 1.2,6.6L3,9C5.5,7.12 8.62,6 12,6C15.38,6 18.5,7.12 21,9L22.8,6.6C19.79,4.34 16.05,3 12,3M12,9C9.3,9 6.81,9.89 4.8,11.4L6.6,13.8C8.1,12.67 9.97,12 12,12C14.03,12 15.9,12.67 17.4,13.8L19.2,11.4C17.19,9.89 14.7,9 12,9Z"),
            ("nightlight", "Night light", "M17.75,4.09L15.22,6.03L16.13,9.09L13.5,7.28L10.87,9.09L11.78,6.03L9.25,4.09L12.44,4L13.5,1L14.56,4L17.75,4.09M18.97,15.95C19.8,15.87 20.69,17.05 20.16,17.8C19.84,18.25 19.5,18.67 19.08,19.07C15.17,23 8.84,23 4.94,19.07C1.03,15.17 1.03,8.83 4.94,4.93C5.34,4.53 5.76,4.17 6.21,3.85C6.96,3.32 8.14,4.21 8.06,5.04C7.79,7.9 8.75,10.87 10.95,13.06C13.14,15.26 16.1,16.22 18.97,15.95Z"),
            ("battery", "Power", "M16.67,4H15V2H9V4H7.33A1.33,1.33 0 0,0 6,5.33V20.67C6,21.4 6.6,22 7.33,22H16.67A1.33,1.33 0 0,0 18,20.67V5.33C18,4.6 17.4,4 16.67,4Z"),
            ("focus_assist", "Focus", "M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2M17,13H7V11H17V13Z"),
            ("screenshot", "Capture", "M4,4H7L9,2H15L17,4H20A2,2 0 0,1 22,6V18A2,2 0 0,1 20,20H4A2,2 0 0,1 2,18V6A2,2 0 0,1 4,4M12,7A5,5 0 0,0 7,12A5,5 0 0,0 12,17A5,5 0 0,0 17,12A5,5 0 0,0 12,7Z"),
            ("downloads", "Downloads", "M5,20H19V18H5M19,9H15V3H9V9H5L12,16L19,9Z"),
            ("explorer", "Explorer", "M10,4H4C2.89,4 2,4.89 2,6V18A2,2 0 0,0 4,20H20A2,2 0 0,0 22,18V8C22,6.89 21.1,6 20,6H12L10,4Z")
        };
        foreach (var (key, label, icon) in actions)
        {
            var btn = new Button
            {
                Style = (Style)Resources["QuickTile"],
                Content = label,
                Tag = Geometry.Parse(icon),
                Margin = new Thickness(0, 0, 0, 8)
            };
            string kCopy = key;
            btn.Click += (_, _) => _engine.QuickControls.OpenSystemShortcut(kCopy);
            QuickControlsWrap.Children.Add(btn);
        }
    }

    private void HighlightTabs()
    {
        (Button Btn, FrameworkElement Content)[] map =
        {
            (TabAudioBtn, AudioTab),
            (TabNetworkBtn, NetworkTab),
            (TabShortcutsBtn, ShortcutsTab)
        };
        foreach (var (b, c) in map)
        {
            bool active = c.Visibility == Visibility.Visible;
            b.Background = active ? (Brush)FindResource("Brush.ControlHover") : Brushes.Transparent;
            b.Foreground = (Brush)FindResource(active ? "Brush.TextPrimary" : "Brush.TextSecondary");
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnCollapseClicked(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke(this, EventArgs.Empty);
    private void OnTabAudioClicked(object sender, RoutedEventArgs e) => SelectTab("audio");
    private void OnTabNetworkClicked(object sender, RoutedEventArgs e) => SelectTab("network");
    private void OnTabShortcutsClicked(object sender, RoutedEventArgs e) => SelectTab("shortcuts");

    private void OnMasterSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || _engine is null) return;
        int val = (int)Math.Round(e.NewValue);
        var audio = _engine.Audio;
        _volume.Post(() => audio.SetMasterVolume(val));
        MasterVolValueText.Text = $"{val}%";
    }

    private void OnMasterMuteClicked(object sender, RoutedEventArgs e)
    {
        ChangeAudio(a => a.SetMasterMute(!a.GetSnapshot().IsMasterMuted));
    }

    private void OnMicMuteClicked(object sender, RoutedEventArgs e)
    {
        ChangeAudio(a => a.SetMicrophoneMute(!a.GetSnapshot().IsMicrophoneMuted));
    }

    private async void OnOutputDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _engine is null) return;
        if (OutputDeviceCombo.SelectedItem is ComboBoxItem cbi && cbi.Tag is string id)
        {
            var audio = _engine.Audio;
            var (ok, msg) = await Task.Run(() => audio.SwitchDefaultDevice(id, AudioEndpointDirection.Playback));
            AudioStatusBanner.Text = msg;
            if (ok) RenderAudio();
        }
    }

    private void OnTestInternetClicked(object sender, RoutedEventArgs e) => WatchInternet();

    private void OnBrightnessChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressEvents || _engine is null) return;
        int val = (int)Math.Round(e.NewValue);
        BrightnessValueText.Text = $"{val}%";
        _pendingBrightness = val;
        if (!_applyingBrightness)
            _ = ApplyBrightnessAsync();
    }

    private int? _pendingBrightness;
    private bool _applyingBrightness;

    // WMI is slow, so apply in the background and skip values the slider has already moved past.
    private async Task ApplyBrightnessAsync()
    {
        _applyingBrightness = true;
        try
        {
            while (_pendingBrightness is int val && _engine is { } engine)
            {
                _pendingBrightness = null;
                var (ok, msg) = await Task.Run(() => engine.QuickControls.SetBrightness(val));
                BrightnessValueText.Text = ok ? $"{val}%" : "Error";
                BrightnessNoteText.Text = msg;
            }
        }
        finally
        {
            _applyingBrightness = false;
        }
    }
}
