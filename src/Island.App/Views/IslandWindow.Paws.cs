using Island.App.Controls;
using Island.Core.Models;

namespace Island.App.Views;

/// <summary>While an agent works, the pet lets go of the pill and its paws walk along the top of the screen.</summary>
public partial class IslandWindow
{
    private WalkingPaws? _paws;
    private DateTime _pawsFromUtc;

    internal bool ArePawsOut { get; private set; }

    private bool ShouldWalkPaws()
    {
        if (!_settings.WalkingPawsEnabled || !_settings.PetEnabled || !_settings.AgentIntelligenceEnabled || MotionIsOff
            || _isFullscreenBlocked || _openedOverFullscreen || _stateMachine.CurrentState == IslandState.Notification)
            return false;

        var sessions = _agentRouter.GetSessionsSnapshot();
        if (sessions.Any(s => s.IsWaiting) || !sessions.Any(s => s.IsActivelyWorking && s.HasCompactBannerActivity()))
            return false;

        // After the pill has gone, or after its few seconds when something keeps it on screen
        return _tucked
            ? (double)GetValue(TuckAmountProperty) >= 1
            : !ShouldTuck() && !_agentPillOwed && DateTime.UtcNow >= _pawsFromUtc && DateTime.UtcNow >= _agentPillUntilUtc;
    }

    private void UpdatePaws()
    {
        bool walk = ShouldWalkPaws();
        if (walk == ArePawsOut)
            return;
        ArePawsOut = walk;
        PlacePeeker();
        if (_suppressEnvironmentHooks)
            return;
        if (walk)
            PlacePaws();
        else
            _paws?.Rest();
    }

    private void PlacePaws()
    {
        if (!ArePawsOut || _suppressEnvironmentHooks)
            return;
        if (_paws is null)
        {
            _paws = new WalkingPaws();
            Closed += (_, _) => _paws.Close();
        }
        _paws.Walk(_targetMonitor.BoundsPx, _targetMonitor.ScaleFactor);
    }
}
