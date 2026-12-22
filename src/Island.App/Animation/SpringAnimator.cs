using System.Windows.Media;

namespace Island.App.Animation;

public enum MotionProfile
{
    Emergence = 0,
    Expansion = 1,
    Collapse = 2,
    StateMorph = 3,
    Disappearance = 4
}

public readonly record struct SpringStateSnapshot(
    double Width,
    double Height,
    double CornerRadius,
    double Scale,
    double Opacity,
    double ShadowStrength);

internal readonly record struct SpringParameters(
    double Stiffness,
    double Damping,
    double Mass,
    double OpacityStiffness,
    double OpacityDamping);

/// <summary>
/// 6-axis interruptible physics spring engine (Width, Height, CornerRadius, Scale, Opacity, Shadow)
/// with distinct motion profiles for Emergence, Expansion, Collapse, StateMorph, and Disappearance.
/// Uses 2x symplectic Euler sub-stepping driven by CompositionTarget.Rendering only while active
/// (0% idle CPU/GPU) and delivers identical timing on 60Hz, 120Hz, 165Hz, and 240Hz displays.
/// </summary>
public sealed class SpringAnimator : IDisposable
{
    private readonly Action<SpringStateSnapshot> _onStep;
    private readonly Action<MotionProfile>? _onSettled;

    private double _width, _height, _radius, _scale, _opacity, _shadow;
    private double _tWidth, _tHeight, _tRadius, _tScale, _tOpacity, _tShadow;
    private double _vWidth, _vHeight, _vRadius, _vScale, _vOpacity, _vShadow;

    private MotionProfile _activeProfile = MotionProfile.StateMorph;
    private TimeSpan _lastRenderTime = TimeSpan.Zero;
    private readonly System.Diagnostics.Stopwatch _startWatch = new();
    private bool _isRunning;
    private bool _disposed;

    public double SpeedMultiplier { get; set; } = 1.0;
    public bool AnimationsEnabled { get; set; } = true;
    public bool ReducedMotion { get; set; } = false;
    public Island.Core.Models.AnimationIntensity Intensity { get; set; } = Island.Core.Models.AnimationIntensity.Balanced;
    public bool IsAnimating => _isRunning;

    public SpringStateSnapshot CurrentSnapshot => new(_width, _height, _radius, _scale, _opacity, _shadow);
    public SpringStateSnapshot TargetSnapshot => new(_tWidth, _tHeight, _tRadius, _tScale, _tOpacity, _tShadow);
    public MotionProfile ActiveProfile => _activeProfile;

    public SpringAnimator(
        SpringStateSnapshot initial,
        Action<SpringStateSnapshot> onStep,
        Action<MotionProfile>? onSettled = null)
    {
        _width = _tWidth = initial.Width;
        _height = _tHeight = initial.Height;
        _radius = _tRadius = initial.CornerRadius;
        _scale = _tScale = initial.Scale;
        _opacity = _tOpacity = initial.Opacity;
        _shadow = _tShadow = initial.ShadowStrength;

        _onStep = onStep;
        _onSettled = onSettled;
    }

    public void SnapTo(SpringStateSnapshot target, MotionProfile profile = MotionProfile.StateMorph)
    {
        Stop();
        _activeProfile = profile;
        _width = _tWidth = target.Width;
        _height = _tHeight = target.Height;
        _radius = _tRadius = target.CornerRadius;
        _scale = _tScale = target.Scale;
        _opacity = _tOpacity = target.Opacity;
        _shadow = _tShadow = target.ShadowStrength;

        _vWidth = _vHeight = _vRadius = _vScale = _vOpacity = _vShadow = 0;
        _onStep(CurrentSnapshot);
        _onSettled?.Invoke(profile);
    }

    /// <summary>
    /// Smoothly retargets all 6 axes from their instantaneous position and velocity without restarting loops.
    /// </summary>
    public void AnimateTo(SpringStateSnapshot target, MotionProfile profile)
    {
        if (_disposed) return;

        if (!AnimationsEnabled)
        {
            SnapTo(target, profile);
            return;
        }

        _activeProfile = profile;
        _tWidth = target.Width;
        _tHeight = target.Height;
        _tRadius = target.CornerRadius;
        _tScale = ReducedMotion ? 1.0 : target.Scale;
        _tOpacity = target.Opacity;
        _tShadow = target.ShadowStrength;

        if (ReducedMotion)
            _scale = 1.0;

        if (AlreadyAtRest())
        {
            SnapTo(new SpringStateSnapshot(_tWidth, _tHeight, _tRadius, _tScale, _tOpacity, _tShadow), profile);
            return;
        }

        if (!_isRunning)
        {
            _lastRenderTime = TimeSpan.Zero;
            _startWatch.Restart();
            _isRunning = true;
            CompositionTarget.Rendering += OnCompositionRendering;
        }
    }

    /// <summary>
    /// Seeds instantaneous starting geometry/velocity cleanly (used before emerging from hidden).
    /// </summary>
    public void PrimeState(SpringStateSnapshot startState)
    {
        Stop();
        _width = startState.Width;
        _height = startState.Height;
        _radius = startState.CornerRadius;
        _scale = ReducedMotion ? 1.0 : startState.Scale;
        _opacity = startState.Opacity;
        _shadow = startState.ShadowStrength;
        _vWidth = _vHeight = _vRadius = _vScale = _vOpacity = _vShadow = 0;
        _onStep(CurrentSnapshot);
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            Stop();
            return;
        }

        if (e is not RenderingEventArgs args)
            return;

        double dt;
        if (_lastRenderTime == TimeSpan.Zero)
        {
            _lastRenderTime = args.RenderingTime;
            dt = Math.Clamp(_startWatch.Elapsed.TotalSeconds, 0.008, 0.022);
        }
        else
        {
            dt = (args.RenderingTime - _lastRenderTime).TotalSeconds;
            _lastRenderTime = args.RenderingTime;
            if (dt <= 0) return;
        }

        dt = Math.Min(dt, 0.032) * Math.Clamp(SpeedMultiplier, 0.5, 2.0);
        StepPhysics(dt);
    }

    internal void StepPhysics(double dt)
    {
        var p = GetParameters(_activeProfile, ReducedMotion, Intensity);

        // 2x symplectic Euler sub-steps keep phase accuracy locked across 60Hz–240Hz displays
        double subDt = dt * 0.5;
        for (int s = 0; s < 2; s++)
        {
            StepAxis(ref _width, ref _vWidth, _tWidth, p.Stiffness, p.Damping, p.Mass, subDt, 20.0, 504.0);
            StepAxis(ref _height, ref _vHeight, _tHeight, p.Stiffness, p.Damping, p.Mass, subDt, 16.0, 468.0);
            StepAxis(ref _radius, ref _vRadius, _tRadius, p.Stiffness, p.Damping, p.Mass, subDt, 6.0, 64.0);
            StepAxis(ref _scale, ref _vScale, _tScale, p.Stiffness * 1.05, p.Damping * 1.06, p.Mass, subDt, 0.85, 1.03);
            StepAxis(ref _opacity, ref _vOpacity, _tOpacity, p.OpacityStiffness, p.OpacityDamping, 1.0, subDt, 0.0, 1.0);
            StepAxis(ref _shadow, ref _vShadow, _tShadow, p.OpacityStiffness * 0.9, p.OpacityDamping, 1.0, subDt, 0.0, 1.0);
        }

        _onStep(CurrentSnapshot);

        if (AlreadyAtRest())
        {
            var settledProfile = _activeProfile;
            _width = _tWidth;
            _height = _tHeight;
            _radius = _tRadius;
            _scale = _tScale;
            _opacity = _tOpacity;
            _shadow = _tShadow;
            _vWidth = _vHeight = _vRadius = _vScale = _vOpacity = _vShadow = 0;
            _onStep(CurrentSnapshot);
            Stop();
            _onSettled?.Invoke(settledProfile);
        }
    }

    private bool AlreadyAtRest()
        => IsAxisSettled(_width, _vWidth, _tWidth, 0.35, 2.0) &&
           IsAxisSettled(_height, _vHeight, _tHeight, 0.35, 2.0) &&
           IsAxisSettled(_radius, _vRadius, _tRadius, 0.25, 1.5) &&
           IsAxisSettled(_scale, _vScale, _tScale, 0.003, 0.03) &&
           IsAxisSettled(_opacity, _vOpacity, _tOpacity, 0.008, 0.05) &&
           IsAxisSettled(_shadow, _vShadow, _tShadow, 0.012, 0.06);

    private static SpringParameters GetParameters(MotionProfile profile, bool reducedMotion, Island.Core.Models.AnimationIntensity intensity)
    {
        if (reducedMotion)
            return new SpringParameters(360.0, 40.0, 1.0, 400.0, 40.0);

        var baseParams = profile switch
        {
            MotionProfile.Emergence => new SpringParameters(195.0, 29.0, 1.15, 225.0, 30.5),
            MotionProfile.Expansion => new SpringParameters(215.0, 28.2, 1.08, 250.0, 32.0),
            MotionProfile.Collapse => new SpringParameters(305.0, 34.2, 0.95, 340.0, 36.8),
            MotionProfile.StateMorph => new SpringParameters(255.0, 31.2, 1.0, 290.0, 34.5),
            MotionProfile.Disappearance => new SpringParameters(280.0, 34.5, 0.95, 300.0, 35.0),
            _ => new SpringParameters(215.0, 28.2, 1.08, 250.0, 32.0)
        };

        return intensity switch
        {
            // Tighter critical damping, faster calm transitions
            Island.Core.Models.AnimationIntensity.Subtle => baseParams with
            {
                Stiffness = baseParams.Stiffness * 1.18,
                Damping = baseParams.Damping * 1.16,
                OpacityStiffness = baseParams.OpacityStiffness * 1.15,
                OpacityDamping = baseParams.OpacityDamping * 1.12
            },
            // Expressive Liquid Morph cushion with responsive acceleration
            Island.Core.Models.AnimationIntensity.Expressive => baseParams with
            {
                Stiffness = baseParams.Stiffness * 1.08,
                Damping = baseParams.Damping * 0.90,
                Mass = Math.Max(0.85, baseParams.Mass * 0.96)
            },
            _ => baseParams
        };
    }

    private static void StepAxis(
        ref double value,
        ref double velocity,
        double target,
        double stiffness,
        double damping,
        double mass,
        double dt,
        double minVal,
        double maxVal)
    {
        double displacement = value - target;
        double force = (-stiffness * displacement) - (damping * velocity);
        double accel = force / mass;
        velocity += accel * dt;
        value += velocity * dt;

        if (value < minVal)
        {
            value = minVal;
            if (velocity < 0) velocity = 0;
        }
        else if (value > maxVal)
        {
            value = maxVal;
            if (velocity > 0) velocity = 0;
        }
    }

    private static bool IsAxisSettled(double value, double velocity, double target, double posEps, double velEps)
        => Math.Abs(value - target) < posEps && Math.Abs(velocity) < velEps;

    private void Stop()
    {
        if (_isRunning)
        {
            CompositionTarget.Rendering -= OnCompositionRendering;
            _isRunning = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
