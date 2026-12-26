using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Island.Core.Adaptive;
using Island.Core.Models;
using Island.Core.Modules;
using Island.Core.Services;

namespace Island.App.Views;

public partial class OnboardingWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly StartupService _startupService;
    private readonly PersonaAndRecapService _personas;
    private readonly ModuleRegistryService _modules;

    private int _step = 1;
    private string _selectedPersonaId;
    private readonly Dictionary<string, CheckBox> _moduleChecks = new(StringComparer.OrdinalIgnoreCase);

    public OnboardingWindow(
        SettingsService settingsService,
        StartupService startupService,
        PersonaAndRecapService personas,
        ModuleRegistryService modules)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _startupService = startupService;
        _personas = personas;
        _modules = modules;

        var cur = settingsService.Current;
        _selectedPersonaId = cur.ActivePersonaId;
        OnboardHistoryCheck.IsChecked = cur.DesktopMemoryEnabled;
        OnboardClipboardCheck.IsChecked = cur.ClipboardMonitoringEnabled;
        OnboardChatGptBridgeCheck.IsChecked = cur.ChatGptBrowserBridgeEnabled;
        OnboardStartupCheck.IsChecked = cur.StartWithWindows;
        OnboardCityBox.Text = cur.WeatherLocationQuery;

        BuildPersonaCards();
        BuildModuleToggles();
        RenderStep();
    }

    private void BuildPersonaCards()
    {
        PersonaChoicesPanel.Children.Clear();
        foreach (var p in _personas.GetAllPersonas().Where(x => x.IsBuiltIn))
        {
            bool active = string.Equals(p.PersonaId, _selectedPersonaId, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Style = (Style)Application.Current.Resources["SecondaryGlassButtonStyle"],
                Width = 156, // three across
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 8, 8),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                BorderBrush = active
                    ? (Brush)Application.Current.Resources["Brush.AccentPrimary"]
                    : (Brush)Application.Current.Resources["Brush.GlassBorder"]
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = p.Name, Style = (Style)Application.Current.Resources["Type.Headline"], FontSize = 13 });
            sp.Children.Add(new TextBlock { Text = p.Description, Style = (Style)Application.Current.Resources["Type.Caption"], FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            btn.Content = sp;

            string pid = p.PersonaId;
            btn.Click += (_, _) =>
            {
                _selectedPersonaId = pid;
                BuildPersonaCards();
            };
            PersonaChoicesPanel.Children.Add(btn);
        }
    }

    private void BuildModuleToggles()
    {
        ModuleCheckPanel.Children.Clear();
        _moduleChecks.Clear();
        string[] quickIds = { "weather", "daily-briefing", "tasks", "notes", "calendar", "media", "audio-control", "network", "agents", "downloads", "file-drop", "mini-tools" };
        foreach (var id in quickIds)
        {
            var mod = _modules.Get(id);
            if (mod is null) continue;
            var cb = new CheckBox
            {
                Style = (Style)Application.Current.Resources["AppleToggleSwitchStyle"],
                IsChecked = mod.IsEnabled,
                VerticalAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetName(cb, mod.DisplayName);
            var row = new DockPanel { Width = 156, Margin = new Thickness(0, 0, 8, 10) };
            DockPanel.SetDock(cb, Dock.Right);
            row.Children.Add(cb);
            row.Children.Add(new TextBlock
            {
                Text = mod.DisplayName,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            _moduleChecks[id] = cb;
            ModuleCheckPanel.Children.Add(row);
        }
    }

    private void RenderStep()
    {
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        BackBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Content = _step == 3 ? "Finish Setup" : "Continue";
        StepCounterText.Text = $"Step {_step} of 3";
        StepHeadlineText.Text = _step switch
        {
            1 => "Choose your workspace.",
            2 => "Pick your companion modules.",
            _ => "Privacy & control."
        };
    }

    private void OnBackClicked(object sender, RoutedEventArgs e)
    {
        if (_step > 1) { _step--; RenderStep(); }
    }

    private void OnNextClicked(object sender, RoutedEventArgs e)
    {
        if (_step < 3)
        {
            _step++;
            RenderStep();
            return;
        }
        SaveAndFinish();
    }

    private void OnSkipClicked(object sender, RoutedEventArgs e)
    {
        var updated = _settingsService.Current.Clone();
        updated.OnboardingCompleted = true;
        _settingsService.Update(updated);
        Close();
    }

    private void SaveAndFinish()
    {
        var updated = _settingsService.Current.Clone();
        _personas.ApplyPersonaToSettings(_selectedPersonaId, updated);
        if (OnboardThemeCombo.SelectedItem is ComboBoxItem cbi && cbi.Tag is string tag && Enum.TryParse<IslandThemeId>(tag, out var theme))
            updated.Theme = theme;

        foreach (var (id, cb) in _moduleChecks)
            updated.ModuleEnabledStates[id] = cb.IsChecked == true;

        updated.WeatherEnabled = _moduleChecks.TryGetValue("weather", out var wx) ? wx.IsChecked == true : updated.WeatherEnabled;
        updated.WeatherLocationQuery = OnboardCityBox.Text.Trim();
        updated.BriefingEnabled = _moduleChecks.TryGetValue("daily-briefing", out var br) ? br.IsChecked == true : updated.BriefingEnabled;
        updated.CalendarEnabled = _moduleChecks.TryGetValue("calendar", out var cal) ? cal.IsChecked == true : updated.CalendarEnabled;
        updated.MediaIntegrationEnabled = _moduleChecks.TryGetValue("media", out var med) ? med.IsChecked == true : updated.MediaIntegrationEnabled;
        updated.AgentIntelligenceEnabled = _moduleChecks.TryGetValue("agents", out var ag) ? ag.IsChecked == true : updated.AgentIntelligenceEnabled;

        updated.DesktopMemoryEnabled = OnboardHistoryCheck.IsChecked == true;
        updated.ClipboardMonitoringEnabled = OnboardClipboardCheck.IsChecked == true;
        updated.ChatGptBrowserBridgeEnabled = OnboardChatGptBridgeCheck.IsChecked == true;
        updated.StartWithWindows = OnboardStartupCheck.IsChecked == true;
        updated.OnboardingCompleted = true;

        _settingsService.Update(updated);
        _startupService.SetEnabled(updated.StartWithWindows);
        Close();
    }
}
