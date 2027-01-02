using Island.App.Controls;
using Island.Core.Models;

namespace Island.App.Views;

/// <summary>While an agent works, the pet leaves the pill and swings along the top of the screen at half its size.</summary>
public partial class IslandWindow
{
    private WalkingPet? _walkingPet;
    private DateTime _petWalksFromUtc;

    internal bool IsPetWalking { get; private set; }

    private bool ShouldPetWalk()
    {
        if (!_settings.WalkingPetEnabled || !_settings.PetEnabled || !_settings.AgentIntelligenceEnabled || MotionIsOff
            || _isFullscreenBlocked || _openedOverFullscreen || _stateMachine.CurrentState == IslandState.Notification)
            return false;

        var sessions = _agentRouter.GetSessionsSnapshot();
        if (sessions.Any(s => s.IsWaiting) || !sessions.Any(s => s.IsActivelyWorking && s.HasCompactBannerActivity()))
            return false;

        // After the pill has gone, or after its few seconds when something keeps it on screen
        return _tucked
            ? !_tuckSliding
            : !ShouldTuck() && !_agentPillOwed && DateTime.UtcNow >= _petWalksFromUtc && DateTime.UtcNow >= _agentPillUntilUtc;
    }

    private void UpdateWalkingPet()
    {
        bool walk = ShouldPetWalk();
        if (walk == IsPetWalking)
            return;
        IsPetWalking = walk;
        PlacePeeker();
        if (_suppressEnvironmentHooks)
            return;
        if (walk)
            PlaceWalkingPet();
        else
            _walkingPet?.Rest();
    }

    private void PlaceWalkingPet()
    {
        if (!IsPetWalking || _suppressEnvironmentHooks)
            return;
        if (_walkingPet is null)
        {
            _walkingPet = new WalkingPet();
            Closed += (_, _) => _walkingPet.Close();
        }
        if (_look is not null)
            _walkingPet.Skin = _look.Pet;
        _walkingPet.Walk(_targetMonitor.BoundsPx, _targetMonitor.ScaleFactor);
    }
}
