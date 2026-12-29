using System.Windows;
using System.Windows.Media.Animation;
using Island.App.Controls;
using Island.Core.Interop;
using Island.Core.Models;
using Island.Core.State;

namespace Island.App.Views;

/// <summary>With the pet off, a finished agent gets a split-flap board. It drops in and stays until the pointer moves onto it, it is clicked, or a minute has passed.</summary>
public partial class IslandWindow
{
    private const double DropSeconds = 0.5;
    private const double DropPast = 5; // how far below its place it dips before settling
    private const int ArrivalMs = 600;

    private long _doneShownAt;
    private long? _doneTouchedAt;
    private NativeMethods.POINT _doneCursor; // where the pointer was when the board appeared
    internal (int X, int Y) DoneCursor => (_doneCursor.X, _doneCursor.Y);
    private bool _doneOverPanel;

    internal TimeSpan DoneStays { get; set; } = TimeSpan.FromSeconds(60);
    internal TimeSpan DoneLeavesAfterTouch { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long the Done board has left, or null when it is not up.</summary>
    internal TimeSpan? DoneTimeLeft => IsDoneShowing && _notificationTimer.IsEnabled ? _notificationTimer.Interval : null;

    private bool IsDoneShowing => IsBoardShowing && _boardKind == NotificationKind.AgentDone;

    private void StartDoneTime(IslandState cameOver)
    {
        _doneShownAt = Environment.TickCount64;
        _doneTouchedAt = null;
        NativeMethods.GetCursorPos(out _doneCursor);
        if (cameOver != IslandState.Notification) // otherwise it follows another alert, over the same thing
            _doneOverPanel = cameOver != IslandState.Compact;
        UpdateDoneTime();
    }

    // It gets its few seconds whatever happens, and the rest of the minute only while nothing else needs the place:
    // another alert, an open panel underneath, or the same agent already at work again
    private void UpdateDoneTime()
    {
        if (_notificationService.ActiveNotification is not { Kind: NotificationKind.AgentDone } done
            || _boardKind is null || DoneSign.IsClimbing)
            return;

        bool wanted = _notificationService.PendingCount > 0 || _doneOverPanel || !IsBoardShowing
            || _agentRouter.StateManager.GetSession(done.AgentSessionKey ?? string.Empty) is { IsActivelyWorking: true };
        double full = (_signUp ? SignStays : DoneStays).TotalMilliseconds;
        double shortly = BoardHold.TotalMilliseconds + (MotionIsOff ? 0 : (_signUp ? SignPet.DropSeconds : DropSeconds + SplitFlapBoard.FlipSeconds) * 1000);
        double end = _doneShownAt + (wanted ? Math.Min(shortly, full) : full);
        if (_doneTouchedAt is { } touched)
            end = Math.Min(end, touched + DoneLeavesAfterTouch.TotalMilliseconds);
        if (_signUp)
            end = Math.Max(end, _signLeftAt + 500); // time to come back after slipping off the edge

        _notificationTimer.Stop();
        _notificationTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, end - Environment.TickCount64));
        _notificationTimer.Start();
    }

    private void OnPointerEnteredBoard()
    {
        if (NativeMethods.GetCursorPos(out var at))
            PointerEnteredDone(at.X, at.Y);
    }

    /// <summary>The pointer is on the board. It only counts when the pointer came to the board, not the board to the pointer.</summary>
    internal void PointerEnteredDone(int x, int y)
    {
        if (!IsDoneShowing || _signUp || _doneTouchedAt is not null
            || Environment.TickCount64 - _doneShownAt < ArrivalMs || (x == _doneCursor.X && y == _doneCursor.Y))
            return;
        _doneTouchedAt = Environment.TickCount64;
        UpdateDoneTime();
    }

    /// <summary>Comes down from past the top of the screen, dips a little too far and settles.</summary>
    private void DropBoardIn(bool fromHidden)
    {
        var pill = GetTargetGeometry(IslandState.Notification);
        if (fromHidden)
            _animator.SnapTo(new Animation.SpringStateSnapshot(pill.Width, pill.Height, pill.CornerRadius, 1, 1, 1));

        double distance = CapsuleRoot.Margin.Top + pill.Height - ScreenTopInHost();
        double speed = Math.Clamp(_settings.AnimationSpeed, 0.5, 2.0);
        double from = fromHidden ? 1 : (double)GetValue(TuckAmountProperty);
        _tuckTarget = 0;
        _tuckSliding = true;
        SetTuckLift(Math.Max(0, -ScreenTopInHost()));
        BeginAnimation(TuckAmountProperty, null);
        SetValue(TuckAmountProperty, 0.0);

        var drop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        double at = 0;
        void To(double value, double seconds, EasingMode mode)
        {
            at += seconds / speed;
            drop.KeyFrames.Add(new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at)),
                new SineEase { EasingMode = mode }));
        }
        drop.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (from < 1)
            To(1, 0.12, EasingMode.EaseIn); // whatever was there leaves first
        To(-DropPast / distance, from < 1 ? 0.22 : 0.3, EasingMode.EaseOut);
        To(0, 0.16, EasingMode.EaseInOut);
        drop.Completed += (_, _) =>
        {
            if (_tuckTarget == 0)
                EndTuckMove();
        };
        BeginAnimation(TuckAmountProperty, drop);
        PlaceTuck();
    }
}
