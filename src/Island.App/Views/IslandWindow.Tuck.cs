using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Island.App.Themes;
using Island.Core.Interop;
using Island.Core.Models;
using Island.Core.State;

namespace Island.App.Views;

/// <summary>While an agent works, the pill shows for a moment and then slides up past the top of the screen,
/// leaving only the pet, or a thin sliver of the pill, until the pointer comes to it.</summary>
public partial class IslandWindow
{
    private const double TuckedWidth = 88; // the pet hangs in the middle of it
    private const double SliverHeight = 4;

    /// <summary>0 with the pill in place, 1 with it past the top of the screen.</summary>
    private static readonly DependencyProperty TuckAmountProperty = DependencyProperty.Register(
        "TuckAmount", typeof(double), typeof(IslandWindow),
        new PropertyMetadata(0.0, (d, _) => ((IslandWindow)d).PlaceTuck()));

    private readonly TranslateTransform _tuckShift = new();
    private readonly Dictionary<string, int> _announcedTurns = new();
    private DispatcherTimer? _tuckTimer;
    private DateTime _agentPillUntilUtc;
    private bool _agentPillOwed; // another alert covered the pill during its moment
    private bool _tucked;
    private bool _pillHovered;
    private double _tuckTarget;
    private bool _tuckSliding;
    private long _untuckedAt = -1000;
    private double _tuckLift; // only when the island sits so low that its window misses the top of the screen

    internal TimeSpan AgentPillTime { get; set; } = TimeSpan.FromSeconds(4);
    internal bool IsTucked => _tucked;

    private bool IsEdgePlain => IsBoardShowing || _tucked;

    private bool IsAgentBusy() => _settings.AgentIntelligenceEnabled &&
        _agentRouter.GetSessionsSnapshot().Any(s => s.HasCompactBannerActivity() && (s.IsActivelyWorking || s.IsWaiting));

    private bool IsAgentPillUp() => _settings.KeepAgentPillVisible || _pillHovered || _agentPillOwed
        || DateTime.UtcNow < _agentPillUntilUtc || HostRootGrid.ContextMenu?.IsOpen == true;

    // A new turn brings the pill up; the steps inside it do not
    private void NoteAgentStarts()
    {
        var sessions = _agentRouter.GetSessionsSnapshot();
        bool started = false;
        foreach (var s in sessions.Where(s => s.IsActivelyWorking && s.HasCompactBannerActivity()))
        {
            if (_announcedTurns.TryGetValue(s.SessionKey, out int turn) && turn == s.TurnIndex)
                continue;
            _announcedTurns[s.SessionKey] = s.TurnIndex;
            started = true;
        }
        if (started)
            _petWalksFromUtc = DateTime.UtcNow + AgentPillTime;
        foreach (var gone in _announcedTurns.Keys.Except(sessions.Select(s => s.SessionKey)).ToList())
            _announcedTurns.Remove(gone);

        if (!started || !_settings.AgentIntelligenceEnabled || _isFullscreenBlocked)
            return;
        if (_stateMachine.CurrentState == IslandState.Compact)
            ShowAgentPillForAMoment();
        else if (_stateMachine.CurrentState == IslandState.Notification)
            _agentPillOwed = true;
    }

    private void ShowAgentPillForAMoment()
    {
        _agentPillOwed = false;
        _agentPillUntilUtc = DateTime.UtcNow + AgentPillTime;
        if (_tuckTimer is null)
        {
            _tuckTimer = new DispatcherTimer();
            _tuckTimer.Tick += (_, _) =>
            {
                _tuckTimer.Stop();
                EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
                if (!_tucked && !_settings.KeepAgentPillVisible && _stateMachine.CurrentState == IslandState.Compact && IsAgentBusy())
                {
                    _tuckTimer.Interval = TimeSpan.FromSeconds(1); // its menu is open, or a download holds it up
                    _tuckTimer.Start();
                }
            };
            Closed += (_, _) => _tuckTimer.Stop();
        }
        _tuckTimer.Stop();
        _tuckTimer.Interval = AgentPillTime + TimeSpan.FromMilliseconds(30);
        _tuckTimer.Start();
    }

    private void OnTuckStateChanged(IslandState next)
    {
        if (next != IslandState.Compact)
        {
            if (next != IslandState.Notification)
                _agentPillOwed = false;
            else if (_boardKind is null && DateTime.UtcNow < _agentPillUntilUtc)
                _agentPillOwed = true;
            if (_pillHovered)
            {
                _pillHovered = false;
                _pointerMonitor.SetExpandedHoverTracking(false);
            }
            Untuck();
        }
        else if (_agentPillOwed)
        {
            _agentPillOwed = false;
            if (IsAgentBusy())
                ShowAgentPillForAMoment();
        }
    }

    private bool ShouldTuck()
        => _stateMachine.CurrentState == IslandState.Compact && !_isPeeking && !_isFullscreenBlocked
            && !IsPinnedEffective && !_isHoverRevealed && !_interactiveSession
            && IsAgentBusy() && !IsAgentPillUp() && !HasOtherRevealActivity();

    /// <summary>Tucks the island away or brings it back, whichever fits now. True while it is tucked.</summary>
    private bool UpdateTuck()
    {
        if (!ShouldTuck())
        {
            Untuck();
            return false;
        }
        if (_tucked)
            return true;

        bool wasHidden = HostRootGrid.Opacity < 0.1;
        _tucked = true;
        _hoverEmergencePendingExpand = false;
        _motionPhase = IslandMotionPhase.SettledCompact;
        if (!_suppressEnvironmentHooks)
        {
            // Above other windows so the pet can be seen, but every click goes through to what is below
            SetZOrderAndClickThrough(IslandWindowLayer.InteractiveOverlay);
            SetClickThroughStyle(clickThrough: true);
            IsHitTestVisible = false;
            ConfigurePointerMonitor();
        }
        MoveTuck(1, animate: !wasHidden);
        UpdateCompactDisplay();
        AnimateToState(IslandState.Compact);
        return true;
    }

    private void Untuck()
    {
        if (!_tucked)
            return;
        _tucked = false;
        _untuckedAt = Environment.TickCount64;
        if (!_suppressEnvironmentHooks)
            ConfigurePointerMonitor();
        UpdateCompactDisplay();
        if (_stateMachine.CurrentState == IslandState.Compact)
            AnimateToState(IslandState.Compact);
    }

    // The pet or sliver was pointed at: show the pill, and open the panel only on a click
    private void ShowPillFromTuck()
    {
        _pillHovered = true;
        EvaluateAndApplyWindowLayer(allowBackgroundTransition: false);
        MoveTuck(0);
        if (!_suppressEnvironmentHooks)
            _pointerMonitor.SetExpandedHoverTracking(true);
    }

    /// <summary>True when the pointer left a pill that was only being looked at.</summary>
    private bool HidePillAfterHover()
    {
        if (!_pillHovered)
            return false;
        if (HostRootGrid.ContextMenu?.IsOpen == true)
        {
            _pointerMonitor.SetExpandedHoverTracking(true);
            return true;
        }
        _pillHovered = false;
        _pointerMonitor.SetExpandedHoverTracking(false);
        EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
        return true;
    }

    internal void EndAgentPillTimeForTest()
    {
        _tuckTimer?.Stop();
        _agentPillUntilUtc = _petWalksFromUtc = default;
        EvaluateAndApplyWindowLayer(allowBackgroundTransition: true);
    }

    internal void HoverTuckedForTest(bool over)
    {
        if (over)
            ShowPillFromTuck();
        else
            HidePillAfterHover();
    }

    private void MoveTuck(double target, bool animate = true)
    {
        double from = (double)GetValue(TuckAmountProperty);
        if (_tuckTarget == target && (from == target || animate))
            return;
        _tuckTarget = target;
        _tuckSliding = true; // the amount itself already reads as arrived until the first frame
        if (target > 0)
            SetTuckLift(Math.Max(0, -ScreenTopInHost()));

        BeginAnimation(TuckAmountProperty, null);
        SetValue(TuckAmountProperty, target);
        if (!animate || MotionIsOff)
        {
            EndTuckMove();
            return;
        }
        var slide = new DoubleAnimation(from, target, TimeSpan.FromMilliseconds(340 / Math.Clamp(_settings.AnimationSpeed, 0.5, 2.0)))
        {
            EasingFunction = new CubicEase { EasingMode = target > 0 ? EasingMode.EaseInOut : EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        slide.Completed += (_, _) =>
        {
            if (_tuckTarget == target)
                EndTuckMove();
        };
        BeginAnimation(TuckAmountProperty, slide);
    }

    private void EndTuckMove()
    {
        _tuckSliding = false;
        if (_tuckTarget == 0 && (double)GetValue(TuckAmountProperty) == 0)
            SetTuckLift(0);
        PlaceTuck();
        UpdateWalkingPet();
    }

    private void SetTuckLift(double lift)
    {
        if (_tuckLift == lift)
            return;
        _tuckLift = lift;
        RepositionFixedHost();
    }

    // Where the top of the screen falls inside the window when it is in its usual place
    private double ScreenTopInHost() => ShadowPadTop - _islandTopOffsetDip;

    private void PlaceTuck()
    {
        double amount = (double)GetValue(TuckAmountProperty);
        if (amount == 0 && _tuckLift == 0)
        {
            HostRootGrid.RenderTransform = null;
            HostRootGrid.Clip = null;
            CapsuleClipLayer.Opacity = 1;
            _tuckShift.Y = 0;
            return;
        }

        double top = ScreenTopInHost();
        double shows = _settings.PetEnabled ? 0 : SliverHeight;
        double pillBottom = CapsuleRoot.Margin.Top + CapsuleRoot.Height;
        _tuckShift.Y = _tuckLift + amount * (top + shows - pillBottom);
        HostRootGrid.RenderTransform = _tuckShift;
        CapsuleClipLayer.Opacity = Math.Min(1, 1 - amount);

        // Nothing may show on a second screen above this one
        double cut = Math.Max(0, top + _tuckLift - _tuckShift.Y);
        HostRootGrid.Clip = amount <= 0 ? null : new RectangleGeometry(new Rect(0, cut, FixedHostWidth, FixedHostHeight));
    }

    private PixelRect GetPointerZonePx()
    {
        if (!_tucked)
            return GetHoverActivationRectPx();
        try
        {
            FrameworkElement showing = _settings.PetEnabled ? Peeker : CapsuleRoot;
            var a = showing.PointToScreen(new Point(0, 0));
            var b = showing.PointToScreen(new Point(showing.ActualWidth, showing.ActualHeight));
            int top = _targetMonitor.BoundsPx.Top;
            return new PixelRect((int)a.X, top, (int)b.X, Math.Max(top + 6, (int)b.Y));
        }
        catch
        {
            return GetHoverActivationRectPx();
        }
    }
}
