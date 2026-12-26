using System.Windows;
using System.Windows.Input;
using Island.App.Controls;
using Island.App.Themes;
using Island.Core.Models;

namespace Island.App.Views;

public partial class IslandWindow
{
    private DateTime _petCelebratesUntilUtc;

    // Picks what the pet is doing from what is going on, most important first
    private void UpdatePet()
    {
        bool shown = _settings.PetEnabled;
        var visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        CompactPet.Visibility = PeekPet.Visibility = HubPet.Visibility = visibility;
        PeekDateText.Margin = new Thickness(0, 26, shown ? 50 : 20, 0);

        // The pet takes the place of the little status dot
        CompactStatusDot.Width = shown ? 0 : 5.5;
        CompactStatusDot.Margin = new Thickness(0, 0, shown ? 0 : 8, 0);

        PetMood mood = PetMood.Sleep;
        if (shown)
        {
            var counts = _settings.AgentIntelligenceEnabled ? _agentRouter.GetOverviewCounts() : null;
            if (DateTime.UtcNow < _petCelebratesUntilUtc)
                mood = PetMood.Celebrate;
            else if (counts is { WaitingCount: > 0 })
                mood = PetMood.Hop;
            else if (counts is { WorkingCount: > 0 })
                mood = PetMood.Run;
            else if (_latestMetrics.IsBatteryPresent && !_latestMetrics.PowerLineOnline && _latestMetrics.BatteryPercent <= 20)
                mood = PetMood.Tired;
            else if (IsMouseOver || _isPeeking || _stateMachine.CurrentState != IslandState.Compact)
                mood = PetMood.Awake;
        }

        // While it is showing what Claude is doing, the pet stands in for the star badge
        bool forAgent = mood is PetMood.Run or PetMood.Hop;
        CompactAgentBadge.Width = forAgent ? 0 : 18;
        CompactAgentBadge.Margin = new Thickness(0, 0, forAgent ? 0 : 7, 0);

        bool animate = _settings.AnimationsEnabled && !_settings.ReducedMotion && !ThemePalette.IsSystemReducedMotionEnabled();
        CompactPet.SetMood(mood, animate);
        ShowPillPet();
        PeekPet.SetMood(mood, animate);
        HubPet.SetMood(mood, animate);
    }

    private void SetUpPillPet()
    {
        foreach (var picture in new FrameworkElement[] { CompactDownloadIcon, CompactTimerIcon, CompactArtBorder })
            picture.IsVisibleChanged += (_, _) => ShowPillPet();
    }

    // One picture on the pill is enough: the drop steps aside for a download, timer or cover
    private void ShowPillPet()
    {
        bool taken = CompactDownloadIcon.Visibility == Visibility.Visible
            || CompactTimerIcon.Visibility == Visibility.Visible
            || CompactArtBorder.Visibility == Visibility.Visible;
        CompactPet.Visibility = _settings.PetEnabled && !taken ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CelebrateWithPet()
    {
        _petCelebratesUntilUtc = DateTime.UtcNow.AddSeconds(12);
        UpdatePet();
        var done = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(12.2) };
        done.Tick += (_, _) =>
        {
            done.Stop();
            UpdatePet();
        };
        done.Start();
    }

    // Clicking it while it hops goes straight to the agent that is waiting
    private void OnPetClicked(object sender, MouseButtonEventArgs e)
    {
        if (CompactPet.Mood != PetMood.Hop)
            return; // an ordinary click on the pill
        e.Handled = true;
        _isHoverRevealed = true;
        _interactiveSession = true;
        SwitchToState(IslandState.AgentActivity);
    }
}
