namespace Island.Core.Services;

public sealed record LiveActivitySnapshot(
    bool IsActive,
    bool IsRunning,
    string Label,
    TimeSpan Remaining,
    TimeSpan TotalDuration)
{
    public double ProgressFraction => TotalDuration.TotalSeconds > 0
        ? Math.Clamp(1.0 - (Remaining.TotalSeconds / TotalDuration.TotalSeconds), 0, 1)
        : 0;

    public string FormattedRemaining
    {
        get
        {
            var r = Remaining < TimeSpan.Zero ? TimeSpan.Zero : Remaining;
            int totalMin = (int)r.TotalMinutes;
            return $"{totalMin:D2}:{r.Seconds:D2}";
        }
    }

    public static LiveActivitySnapshot Idle => new(false, false, "Focus", TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(25));
}

/// <summary>
/// Event-driven temporary Live Activity focus/countdown timer.
/// Consumes zero background CPU when idle.
/// </summary>
public sealed class LiveActivityService
{
    private readonly object _sync = new();
    private bool _isActive;
    private bool _isRunning;
    private string _label = "Focus";
    private TimeSpan _totalDuration = TimeSpan.FromMinutes(25);
    private TimeSpan _remainingBeforePause = TimeSpan.FromMinutes(25);
    private DateTimeOffset _runStartedUtc;

    public event EventHandler<LiveActivitySnapshot>? Updated;
    public event EventHandler<string>? Completed;

    public LiveActivitySnapshot GetSnapshot()
    {
        lock (_sync)
        {
            if (!_isActive)
                return LiveActivitySnapshot.Idle;

            var remaining = ComputeRemainingLocked();
            return new LiveActivitySnapshot(_isActive, _isRunning, _label, remaining, _totalDuration);
        }
    }

    public void StartPreset(int minutes, string label = "Focus")
    {
        minutes = Math.Clamp(minutes, 1, 180);
        var duration = TimeSpan.FromMinutes(minutes);

        lock (_sync)
        {
            _isActive = true;
            _isRunning = true;
            _label = string.IsNullOrWhiteSpace(label) ? "Focus" : label.Trim();
            _totalDuration = duration;
            _remainingBeforePause = duration;
            _runStartedUtc = DateTimeOffset.UtcNow;
        }

        Updated?.Invoke(this, GetSnapshot());
    }

    public void TogglePauseResume()
    {
        lock (_sync)
        {
            if (!_isActive) return;

            if (_isRunning)
            {
                _remainingBeforePause = ComputeRemainingLocked();
                _isRunning = false;
            }
            else
            {
                if (_remainingBeforePause <= TimeSpan.Zero)
                    _remainingBeforePause = _totalDuration;
                _runStartedUtc = DateTimeOffset.UtcNow;
                _isRunning = true;
            }
        }

        Updated?.Invoke(this, GetSnapshot());
    }

    public void StopAndClear()
    {
        lock (_sync)
        {
            _isActive = false;
            _isRunning = false;
            _remainingBeforePause = _totalDuration;
        }

        Updated?.Invoke(this, GetSnapshot());
    }

    /// <summary>
    /// Called by UI 1-second timer ONLY while LiveActivity is active and running.
    /// </summary>
    public LiveActivitySnapshot Tick()
    {
        string? completedLabel = null;
        LiveActivitySnapshot snap;

        lock (_sync)
        {
            if (_isActive && _isRunning)
            {
                var rem = ComputeRemainingLocked();
                if (rem <= TimeSpan.Zero)
                {
                    completedLabel = _label;
                    _isActive = false;
                    _isRunning = false;
                    _remainingBeforePause = TimeSpan.Zero;
                }
            }

            snap = _isActive
                ? new LiveActivitySnapshot(_isActive, _isRunning, _label, ComputeRemainingLocked(), _totalDuration)
                : LiveActivitySnapshot.Idle;
        }

        Updated?.Invoke(this, snap);
        if (completedLabel is not null)
            Completed?.Invoke(this, completedLabel);

        return snap;
    }

    private TimeSpan ComputeRemainingLocked()
    {
        if (!_isRunning)
            return _remainingBeforePause;

        var elapsed = DateTimeOffset.UtcNow - _runStartedUtc;
        var rem = _remainingBeforePause - elapsed;
        return rem > TimeSpan.Zero ? rem : TimeSpan.Zero;
    }
}
