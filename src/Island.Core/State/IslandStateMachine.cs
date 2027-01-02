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
        double rScale = Math.Clamp(settings.CornerRadiusScale, 0.8, 1.25);
        double R(double baseRadius) => Math.Round(Math.Clamp(baseRadius * rScale, 14.0, 40.0), 1);

        double compactH = hasActiveMedia || hasActiveLiveActivity || hasActiveAgent
            ? Math.Max(settings.CompactHeight, 34)
            : settings.CompactHeight;
        double compactRadius = Math.Round(Math.Clamp((compactH / 2.0) * Math.Min(1.0, rScale), 8.0, compactH / 2.0), 1);

        return state switch
        {
            IslandState.Compact => new IslandGeometry(
                Width: hasActiveAgent
                    ? Math.Max(settings.CompactWidth, 312)
                    : (hasActiveLiveActivity && hasActiveMedia
                        ? Math.Max(settings.CompactWidth, 284)
                        : (hasActiveLiveActivity
                            ? Math.Max(settings.CompactWidth, 240)
                            : (hasActiveMedia ? Math.Max(settings.CompactWidth, 232) : settings.CompactWidth))),
                Height: compactH,
                CornerRadius: compactRadius),

            IslandState.Notification => new IslandGeometry(416, 82, R(34)),
            IslandState.ExpandedHub => new IslandGeometry(416, 292, R(30)),
            IslandState.Media => new IslandGeometry(468, 292, R(36)),
            IslandState.Calendar => new IslandGeometry(472, 460, R(34)),
            IslandState.SystemStatus => new IslandGeometry(476, 396, R(34)),
            IslandState.LiveActivity => new IslandGeometry(468, 284, R(34)),
            IslandState.AgentActivity => new IslandGeometry(496, 432, R(34)),
            IslandState.Intelligence => new IslandGeometry(492, 360, R(34)),
            IslandState.DailyCompanion => new IslandGeometry(492, 428, R(34)),
            IslandState.ControlCentre => new IslandGeometry(492, 460, R(34)),
            IslandState.MiniTools => new IslandGeometry(472, 436, R(34)),
            IslandState.FileDrop => new IslandGeometry(472, 320, R(34)),
            IslandState.StylePicker => new IslandGeometry(492, 348, R(34)),

            _ => new IslandGeometry(settings.CompactWidth, settings.CompactHeight, compactRadius)
        };
    }
}
