using Island.Core.Models;

namespace Island.Core.State;

public sealed class IslandStateMachine
{
    private readonly object _sync = new();
    private IslandState _currentState = IslandState.Compact;
    private IslandState _stateBeforeNotification = IslandState.Compact;

    public IslandState CurrentState
    {
        get { lock (_sync) return _currentState; }
    }

    public event EventHandler<IslandState>? StateChanged;

    public void TransitionTo(IslandState nextState)
    {
        bool changed;
        lock (_sync)
        {
            if (_currentState == nextState)
                return;

            if (nextState == IslandState.Notification && _currentState != IslandState.Notification)
            {
                _stateBeforeNotification = _currentState;
            }
            else if (nextState != IslandState.Notification)
            {
                _stateBeforeNotification = nextState;
            }

            _currentState = nextState;
            changed = true;
        }

        if (changed)
            StateChanged?.Invoke(this, nextState);
    }

    public void ToggleCompactOrHub(bool hasActiveMedia, bool hasActiveLiveActivity = false, bool hasActiveAgent = false)
    {
        IslandState target;
        lock (_sync)
        {
            if (_currentState is IslandState.Compact or IslandState.Notification)
            {
                if (hasActiveAgent)
                    target = IslandState.AgentActivity;
                else if (hasActiveLiveActivity && !hasActiveMedia)
                    target = IslandState.LiveActivity;
                else if (hasActiveMedia)
                    target = IslandState.Media;
                else
                    target = IslandState.ExpandedHub;
            }
            else
            {
                target = IslandState.Compact;
            }
        }

        TransitionTo(target);
    }

    public void RestoreFromNotification()
    {
        IslandState restoreTarget;
        lock (_sync)
        {
            if (_currentState != IslandState.Notification)
                return;

            restoreTarget = _stateBeforeNotification == IslandState.Notification
                ? IslandState.Compact
                : _stateBeforeNotification;
        }

        TransitionTo(restoreTarget);
    }

    public static IslandGeometry GetTargetGeometry(
        IslandState state,
        AppSettings settings,
        bool hasActiveMedia,
        bool hasActiveLiveActivity = false,
        bool hasActiveAgent = false)
    {
        return state switch
        {
            IslandState.Compact => new IslandGeometry(
                Width: hasActiveAgent
                    ? Math.Max(settings.CompactWidth, 296)
                    : (hasActiveLiveActivity && hasActiveMedia
                        ? Math.Max(settings.CompactWidth, 284)
                        : (hasActiveLiveActivity
                            ? Math.Max(settings.CompactWidth, 240)
                            : (hasActiveMedia ? Math.Max(settings.CompactWidth, 232) : settings.CompactWidth))),
                Height: hasActiveMedia || hasActiveLiveActivity || hasActiveAgent
                    ? Math.Max(settings.CompactHeight, 34)
                    : settings.CompactHeight,
                CornerRadius: (hasActiveMedia || hasActiveLiveActivity || hasActiveAgent
                    ? Math.Max(settings.CompactHeight, 34)
                    : settings.CompactHeight) / 2.0),

            IslandState.Notification => new IslandGeometry(
                Width: 416,
                Height: 82,
                CornerRadius: 28),

            IslandState.ExpandedHub => new IslandGeometry(
                Width: 484,
                Height: 282,
                CornerRadius: 30),

            IslandState.Media => new IslandGeometry(
                Width: 468,
                Height: 224,
                CornerRadius: 32),

            IslandState.Calendar => new IslandGeometry(
                Width: 472,
                Height: 460,
                CornerRadius: 30),

            IslandState.SystemStatus => new IslandGeometry(
                Width: 476,
                Height: 372,
                CornerRadius: 30),

            IslandState.LiveActivity => new IslandGeometry(
                Width: 468,
                Height: 196,
                CornerRadius: 30),

            IslandState.AgentActivity => new IslandGeometry(
                Width: 496,
                Height: 432,
                CornerRadius: 30),

            IslandState.Intelligence => new IslandGeometry(
                Width: 492,
                Height: 360,
                CornerRadius: 30),

            IslandState.DailyCompanion => new IslandGeometry(
                Width: 492,
                Height: 428,
                CornerRadius: 30),

            IslandState.ControlCentre => new IslandGeometry(
                Width: 492,
                Height: 424,
                CornerRadius: 30),

            IslandState.MiniTools => new IslandGeometry(
                Width: 472,
                Height: 428,
                CornerRadius: 30),

            IslandState.FileDrop => new IslandGeometry(
                Width: 472,
                Height: 320,
                CornerRadius: 30),

            _ => new IslandGeometry(settings.CompactWidth, settings.CompactHeight, settings.CompactHeight / 2.0)
        };
    }
}
