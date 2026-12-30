using System.Windows;
using System.Windows.Threading;
using Island.App.Animation;
using Island.Core.Models;
using Island.Core.State;

namespace Island.App.Views;

/// <summary>Nothing of the island is on screen while an app is full screen.</summary>
public partial class IslandWindow
{
    private bool _openedOverFullscreen; // asked for from the tray or a shortcut, until it closes again
    private DispatcherTimer? _resizeCheckTimer;
    private int _resizeChecks;

    private void SetFullscreenBlocked(bool blocked)
    {
        _isFullscreenBlocked = blocked;
        // Whatever still runs or fades underneath, none of it is drawn
        HostRootGrid.Visibility = blocked ? Visibility.Hidden : Visibility.Visible;
        if (blocked)
            _popWatcher?.HideNow();
        UpdateWalkingPet();
    }

    private void EnterFullscreen()
    {
        SetFullscreenBlocked(true);
        if (HostRootGrid.ContextMenu is { IsOpen: true } menu)
            menu.IsOpen = false;

        // Only an agent that waits and a finished timer are still worth showing afterwards
        _notificationTimer.Stop();
        _notificationService.DropPassing();
        _agentPillOwed = false;
        _agentPillUntilUtc = default;

        CancelPeek();
        _hoverEmergencePendingExpand = false;
        _isHoverRevealed = false;
        _interactiveSession = false;
        _pillHovered = false;
        _outsideClickMonitor.Stop();
        _pointerMonitor.SetExpandedHoverTracking(false);
        _pointerMonitor.SetPaused(true);
        if (_stateMachine.CurrentState != IslandState.Compact)
            _stateMachine.TransitionTo(IslandState.Compact);

        _tucked = false;
        SetZOrderAndClickThrough(IslandWindowLayer.FullscreenHidden);
        SetClickThroughStyle(clickThrough: true);
        IsHitTestVisible = false;
        _motionPhase = IslandMotionPhase.HiddenBehind;
        var pill = GetTargetGeometry(IslandState.Compact);
        _animator.SnapTo(new SpringStateSnapshot(pill.Width * 0.93, pill.Height * 0.93, pill.CornerRadius, 0.93, 0.0, 0.0), MotionProfile.Disappearance);
        MoveTuck(0, animate: false);
    }

    private void LeaveFullscreen()
    {
        SetFullscreenBlocked(false);
        _pointerMonitor.SetPaused(_qaHoverLock);
        ClearAnsweredAlerts();
        _lastDownloadFinishedUtc = DateTimeOffset.MinValue;
        _petCelebratesUntilUtc = default;
        UpdatePet();
        if (_settings.RestoreAfterFullscreen)
            EmergeCleanlyFromFullscreen();
        ReturnToWaitingAlert();
    }

    // The app in front changed size: a video may have gone full screen, or come back
    private void OnForegroundWindowResized(object? sender, EventArgs e)
    {
        if (_resizeCheckTimer is null)
        {
            _resizeCheckTimer = new DispatcherTimer(DispatcherPriority.Normal);
            _resizeCheckTimer.Tick += (_, _) =>
            {
                // Once right away and once more when the app has finished changing
                if (--_resizeChecks <= 0)
                    _resizeCheckTimer.Stop();
                _resizeCheckTimer.Interval = TimeSpan.FromMilliseconds(400);
                EvaluateFullscreenVisibility();
            };
            Closed += (_, _) => _resizeCheckTimer.Stop();
        }
        _resizeChecks = 2;
        if (_resizeCheckTimer.IsEnabled)
            return;
        _resizeCheckTimer.Interval = TimeSpan.FromMilliseconds(80);
        _resizeCheckTimer.Start();
    }
}
