using System.Windows.Threading;
using Island.Core.Interop;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.App.Services;

/// <summary>
/// Lightweight adaptive Win32 cursor tracker that detects deliberate top-edge dwell
/// without blocking transparent windows or installing global mouse hooks while idle.
/// </summary>
public sealed class PointerProximityMonitor : IDisposable
{
    private const int CoarseIntervalMs = 100;
    private const int StillAfterMs = 600;
    private const int ActiveIntervalMs = 16;

    private readonly Func<PixelRect> _getActivationRectPx;
    private readonly Func<PixelRect?> _getExpandedInteractionRectPx;
    private readonly Action _onHoverActivated;
    private readonly Action _onHoverExitGraceElapsed;
    private readonly DispatcherTimer _timer;

    private bool _hoverEnabled = true;
    private bool _paused;
    private bool _isTrackingExpandedExit;
    private bool _waitingForPointerEntry;
    private int _dwellMs = 90;
    private int _collapseDelayMs = 450;
    private int _monitorTopPx;

    private long _dwellStartedTick;
    private long _outsideStartedTick;
    private bool _cooldownUntilExit;
    private NativeMethods.POINT _lastPoint;
    private long _lastMovedTick;
    private bool _disposed;

    public PointerProximityMonitor(
        Func<PixelRect> getActivationRectPx,
        Func<PixelRect?> getExpandedInteractionRectPx,
        Action onHoverActivated,
        Action onHoverExitGraceElapsed)
    {
        _getActivationRectPx = getActivationRectPx;
        _getExpandedInteractionRectPx = getExpandedInteractionRectPx;
        _onHoverActivated = onHoverActivated;
        _onHoverExitGraceElapsed = onHoverExitGraceElapsed;

        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(CoarseIntervalMs)
        };
        _timer.Tick += (_, _) => OnTick();
    }

    public void Configure(
        bool hoverActivationEnabled,
        HoverSensitivity sensitivity,
        int collapseDelayMs,
        int monitorTopPx)
    {
        _hoverEnabled = hoverActivationEnabled;
        _dwellMs = VisibilityPolicyService.GetActivationDwellMs(sensitivity);
        _collapseDelayMs = Math.Clamp(collapseDelayMs, 200, 1500);
        _monitorTopPx = monitorTopPx;
        UpdateTimerState();
    }

    public void SetExpandedHoverTracking(bool trackingExit, bool waitForEntryFirst = false)
    {
        _isTrackingExpandedExit = trackingExit;
        _waitingForPointerEntry = trackingExit && waitForEntryFirst;
        _outsideStartedTick = 0;
        _dwellStartedTick = 0;
        UpdateTimerState();
    }

    public void SetCooldownUntilPointerLeaves()
    {
        _cooldownUntilExit = true;
        _dwellStartedTick = 0;
    }

    public void SetPaused(bool paused)
    {
        if (_paused == paused)
            return;

        _paused = paused;
        _dwellStartedTick = 0;
        _outsideStartedTick = 0;
        UpdateTimerState();
    }

    private void UpdateTimerState()
    {
        if (_disposed)
            return;

        bool shouldRun = !_paused && (_hoverEnabled || _isTrackingExpandedExit);
        if (shouldRun && !_timer.IsEnabled)
            _timer.Start();
        else if (!shouldRun && _timer.IsEnabled)
            _timer.Stop();
    }

    private void OnTick()
    {
        if (_paused || _disposed)
            return;

        if (!NativeMethods.GetCursorPos(out var pt))
            return;

        long now = Environment.TickCount64;
        bool mouseButtonDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_LBUTTON) & 0x8000) != 0 ||
                               (NativeMethods.GetAsyncKeyState(NativeMethods.VK_RBUTTON) & 0x8000) != 0;

        if (_isTrackingExpandedExit)
        {
            SetInterval(ActiveIntervalMs);
            var interactionRect = _getExpandedInteractionRectPx();
            if (interactionRect is null)
            {
                _outsideStartedTick = 0;
                return;
            }

            bool insideExpanded = VisibilityPolicyService.ContainsPoint(interactionRect, pt.X, pt.Y);

            // When opened remotely (e.g., from bottom-right tray), wait until the cursor enters
            // the expanded island before starting the exit auto-collapse grace timer.
            if (_waitingForPointerEntry)
            {
                if (insideExpanded)
                    _waitingForPointerEntry = false;
                _outsideStartedTick = 0;
                return;
            }

            if (insideExpanded || mouseButtonDown)
            {
                _outsideStartedTick = 0;
            }
            else
            {
                if (_outsideStartedTick == 0)
                    _outsideStartedTick = now;

                if (now - _outsideStartedTick >= _collapseDelayMs)
                {
                    _outsideStartedTick = 0;
                    _isTrackingExpandedExit = false;
                    _waitingForPointerEntry = false;
                    _onHoverExitGraceElapsed();
                }
            }
            return;
        }

        if (!_hoverEnabled)
        {
            SetInterval(CoarseIntervalMs);
            return;
        }

        // Look often only while the pointer is moving near the top of the screen
        if (pt.X != _lastPoint.X || pt.Y != _lastPoint.Y)
        {
            _lastPoint = pt;
            _lastMovedTick = now;
        }
        bool nearTopStrip = pt.Y <= _monitorTopPx + 140 && now - _lastMovedTick < StillAfterMs;
        SetInterval(nearTopStrip ? ActiveIntervalMs : CoarseIntervalMs);

        var activationRect = _getActivationRectPx();
        bool insideZone = VisibilityPolicyService.ContainsPoint(activationRect, pt.X, pt.Y);

        if (!insideZone)
        {
            _dwellStartedTick = 0;
            _cooldownUntilExit = false;
            return;
        }

        if (_cooldownUntilExit || mouseButtonDown)
        {
            _dwellStartedTick = 0;
            return;
        }

        if (_dwellStartedTick == 0)
            _dwellStartedTick = now;

        if (now - _dwellStartedTick >= _dwellMs)
        {
            _dwellStartedTick = 0;
            _cooldownUntilExit = true;
            _onHoverActivated();
        }
    }

    private void SetInterval(int ms)
    {
        var target = TimeSpan.FromMilliseconds(ms);
        if (_timer.Interval != target)
            _timer.Interval = target;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _timer.Stop();
    }
}
