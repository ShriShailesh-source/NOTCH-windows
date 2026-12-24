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
    private long _lastAppSliderTickMs;

    public event EventHandler? BackRequested;
    public event EventHandler? CollapseRequested;

    public ControlCentreView()
    {
        InitializeComponent();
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

    private void RenderAudio()
    {
        var snap = _engine!.Audio.GetSnapshot();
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
                Style = (Style)Application.Current.Resources["Type.Caption"],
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
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(0, 0, 0, 5)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            g.Children.Add(new TextBlock
            {
                Text = label,
                ToolTip = label,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var s = new Slider { Minimum = 0, Maximum = 100, Value = app.VolumePercent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
            string sid = app.SessionIdentifier;
            s.ValueChanged += (_, e) =>
            {
                long nowMs = Environment.TickCount64;
                int pct = (int)Math.Round(e.NewValue);
                if (nowMs - _lastAppSliderTickMs >= 45 || pct <= 0 || pct >= 100)
                {
                    _lastAppSliderTickMs = nowMs;
                    _engine.Audio.SetAppVolume(sid, pct);
                }
            };
            s.PreviewMouseLeftButtonUp += (_, _) => _engine.Audio.SetAppVolume(sid, (int)Math.Round(s.Value));
            Grid.SetColumn(s, 1);
            g.Children.Add(s);

            var mb = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(8, 2, 8, 2), Content = app.IsMuted ? "Unmute" : "Mute" };
            bool nextMute = !app.IsMuted;
            mb.Click += (_, _) => { _engine.Audio.SetAppMute(sid, nextMute); RenderAudio(); };
            Grid.SetColumn(mb, 2);
            g.Children.Add(mb);

            card.Child = g;
            AppSessionsListPanel.Children.Add(card);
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

    private async void RenderNetwork()
    {
        WatchNetwork();
        var engine = _engine!;
        var net = await Task.Run(() => engine.Network.SamplePrimaryAdapter());
        NetAdapterText.Text = net.AdapterName;
        NetQualityText.Text = net.ConnectionQuality;
        NetSpeedText.Text = $"Down {net.DownloadKBps:F1} KB/s · Up {net.UploadKBps:F1} KB/s · Link {net.LinkSpeedMbps} Mbps";
        NetWifiText.Text = !string.IsNullOrWhiteSpace(net.WifiSsid)
            ? $"Wi-Fi: {net.WifiSsid} · Signal {net.WifiSignalPercent}%"
            : $"{net.InterfaceType} interface";

        if (_engine.Network.LastLatencyResult is { } lat)
            NetLatencyText.Text = $"Last check ({lat.MeasuredUtc.LocalDateTime:HH:mm:ss}): {lat.StatusText}";
    }

    private void RenderShortcuts()
    {
        var b = _engine!.QuickControls.GetBrightness();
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

        PersonaWrapPanel.Children.Clear();
        var activeId = _settingsService!.Current.ActivePersonaId;
        foreach (var p in _engine.Personas.GetAllPersonas())
        {
            bool active = string.Equals(p.PersonaId, activeId, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Content = p.Name,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(0, 0, 5, 5),
                Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"],
                Foreground = (Brush)Application.Current.Resources[active ? "Brush.AccentPrimary" : "Brush.TextSecondary"]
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
        (string Key, string Label)[] actions =
        {
            ("display", "Display"),
            ("sound", "Sound"),
            ("bluetooth", "Bluetooth"),
            ("wifi", "Wi-Fi"),
            ("nightlight", "Night Light"),
            ("battery", "Power"),
            ("focus_assist", "Focus Assist"),
            ("screenshot", "Screenshot"),
            ("downloads", "Downloads"),
            ("explorer", "Explorer")
        };
        foreach (var (key, label) in actions)
        {
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["SecondaryGlassButtonStyle"],
                Content = label,
                Padding = new Thickness(11, 6, 11, 6),
                Margin = new Thickness(0, 0, 6, 6)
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
            b.Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"];
            b.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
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
        _engine.Audio.SetMasterVolume(val);
        MasterVolValueText.Text = $"{val}%";
    }

    private void OnMasterMuteClicked(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.Audio.GetSnapshot();
        _engine.Audio.SetMasterMute(!cur.IsMasterMuted);
        RenderAudio();
    }

    private void OnMicMuteClicked(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        var cur = _engine.Audio.GetSnapshot();
        _engine.Audio.SetMicrophoneMute(!cur.IsMicrophoneMuted);
        RenderAudio();
    }

    private void OnOutputDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || _engine is null) return;
        if (OutputDeviceCombo.SelectedItem is ComboBoxItem cbi && cbi.Tag is string id)
        {
            var (ok, msg) = _engine.Audio.SwitchDefaultDevice(id, AudioEndpointDirection.Playback);
            AudioStatusBanner.Text = msg;
            if (ok) RenderAudio();
        }
    }

    private async void OnPingTestClicked(object sender, RoutedEventArgs e)
    {
        if (_engine is null) return;
        NetLatencyText.Text = "Pinging 1.1.1.1…";
        var res = await _engine.Network.RunLatencyCheckAsync("1.1.1.1");
        NetLatencyText.Text = res.StatusText;
    }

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
