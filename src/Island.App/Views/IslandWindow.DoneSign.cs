using System.Windows;
using Island.App.Controls;
using Island.Core.Models;
using Island.Core.State;

namespace Island.App.Views;

/// <summary>With the pet on, a finished agent is announced by him: he drops down under a small pill and waves a DONE sign.</summary>
public partial class IslandWindow
{
    private bool _signUp;
    private long _signLeftAt; // when the pointer last went away

    internal TimeSpan SignStays { get; set; } = TimeSpan.FromSeconds(10);
    internal Func<bool>? PointerOnSignForTest { get; set; }

    private bool IsPointerOnSign => PointerOnSignForTest?.Invoke() ?? (NotificationPanel.IsMouseOver || DoneSign.IsMouseOver);

    private double SignSpeed => Math.Clamp(_settings.AnimationSpeed, 0.5, 2.0);

    private IslandGeometry SignPill()
    {
        DoneNameText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new IslandGeometry(Math.Ceiling(DoneNameText.DesiredSize.Width) + 36, 32, 16);
    }

    private void ShowSign()
    {
        _signLeftAt = 0;
        PlacePeeker(); // the usual one steps away before this one comes
        PlaceSign();
        DoneSign.Show(!MotionIsOff, SignSpeed);
    }

    private void HideSign()
    {
        if (!_signUp)
            return;
        _signUp = false;
        DoneSign.Hide();
    }

    private void PlaceSign()
    {
        if (!_signUp)
            return;
        var spot = new Thickness(PillLeft() + (CapsuleRoot.Width - DoneSign.Width) / 2, CapsuleRoot.Margin.Top + CapsuleRoot.Height - 1, 0, 0);
        if (DoneSign.Margin != spot)
            DoneSign.Margin = spot;
    }

    /// <summary>His time is up. False when there is nothing to wait for and the alert can close now.</summary>
    private bool SignStaysOrClimbs()
    {
        if (!_signUp || !IsBoardShowing)
            return false;
        if (IsPointerOnSign)
            return true; // the pointer leaving starts the timer again
        if (MotionIsOff)
            return false;
        var shown = _notificationService.ActiveNotification;
        DoneSign.Climb(SignSpeed, () =>
        {
            if (ReferenceEquals(shown, _notificationService.ActiveNotification))
                AdvanceOrCloseNotification();
        });
        return true;
    }

    private void OnSignHoverChanged(object sender, System.Windows.Input.MouseEventArgs e) => OnSignPointerChanged();

    internal void OnSignPointerChanged()
    {
        if (!_signUp || IsPointerOnSign)
            return;
        _signLeftAt = Environment.TickCount64;
        UpdateDoneTime();
    }
}
