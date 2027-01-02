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

        bool animate = _settings.AnimationsEnabled && !_settings.ReducedMotion && !ThemePalette.IsSystemReducedMotionEnabled();
        Peeker.SetMood(mood, animate);
        PlacePeeker();
    }

    // It hangs under the left side of the pill, and steps away while a panel is open
    private void PlacePeeker()
    {
        PlaceQuietDot();
        bool show = _settings.PetEnabled && _stateMachine.CurrentState == IslandState.Compact;
        // Its place is kept while the small one is out walking, so pointing there still brings the pill
        Peeker.Visibility = !show ? Visibility.Collapsed : IsPetWalking ? Visibility.Hidden : Visibility.Visible;
        if (!show)
            return;

        var spot = new Thickness(PillLeft() + 18, CapsuleRoot.Margin.Top + CapsuleRoot.Height - 4, 0, 0);
        if (Peeker.Margin != spot)
            Peeker.Margin = spot;
    }

    private double PillLeft()
    {
        double pill = CapsuleRoot.Width;
        double host = HostRootGrid.ActualWidth > 0 ? HostRootGrid.ActualWidth : Width;
        return _settings.PositionAnchor switch
        {
            IslandPositionAnchor.TopLeft => CapsuleRoot.Margin.Left,
            IslandPositionAnchor.TopRight => host - CapsuleRoot.Margin.Right - pill,
            _ => (host - pill) / 2
        };
    }

    private void CelebrateWithPet()
    {
        if (_isFullscreenBlocked)
            return;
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
        e.Handled = true;
        if (Peeker.Mood != PetMood.Hop)
            return;
        _isHoverRevealed = true;
        _interactiveSession = true;
        SwitchToState(IslandState.AgentActivity);
    }
}
