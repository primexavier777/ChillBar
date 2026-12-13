using System;
using System.Diagnostics;
using System.Windows.Media;

namespace WinIslandNative.Services;

/// <summary>
/// Damped harmonic oscillator matching WinIsland's Framer Motion SPRING (stiffness=380, damping=28).
/// Automatically subscribes to CompositionTarget.Rendering only while moving, keeping idle CPU at 0%.
/// </summary>
public sealed class SpringAnimator
{
    private const double Stiffness = 380.0;
    private const double Damping = 28.0;
    private const double Epsilon = 0.08;

    private double _width, _targetWidth, _velWidth;
    private double _height, _targetHeight, _velHeight;
    private double _radius, _targetRadius, _velRadius;

    private bool _isRunning;
    private readonly Stopwatch _clock = new();
    private double _lastSeconds;

    public double Width => _width;
    public double Height => _height;
    public double Radius => _radius;

    public event Action<double, double, double>? FrameUpdated;

    public void SnapTo(double width, double height, double radius)
    {
        _width = _targetWidth = width;
        _height = _targetHeight = height;
        _radius = _targetRadius = radius;
        _velWidth = _velHeight = _velRadius = 0;
        Stop();
        FrameUpdated?.Invoke(_width, _height, _radius);
    }

    public void AnimateTo(double width, double height, double radius)
    {
        _targetWidth = width;
        _targetHeight = height;
        _targetRadius = radius;

        if (!_isRunning)
        {
            _isRunning = true;
            _clock.Restart();
            _lastSeconds = 0;
            CompositionTarget.Rendering += OnRender;
        }
    }

    private void OnRender(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(now - _lastSeconds, 0.033); // Cap dt for stability
        _lastSeconds = now;
        if (dt <= 0.0001) return;

        Step(ref _width, ref _velWidth, _targetWidth, dt);
        Step(ref _height, ref _velHeight, _targetHeight, dt);
        Step(ref _radius, ref _velRadius, _targetRadius, dt);

        bool settled =
            Math.Abs(_targetWidth - _width) < Epsilon && Math.Abs(_velWidth) < Epsilon &&
            Math.Abs(_targetHeight - _height) < Epsilon && Math.Abs(_velHeight) < Epsilon &&
            Math.Abs(_targetRadius - _radius) < Epsilon && Math.Abs(_velRadius) < Epsilon;

        if (settled)
        {
            _width = _targetWidth;
            _height = _targetHeight;
            _radius = _targetRadius;
            _velWidth = _velHeight = _velRadius = 0;
            Stop();
        }

        FrameUpdated?.Invoke(_width, _height, _radius);
    }

    private static void Step(ref double current, ref double velocity, double target, double dt)
    {
        double force = (target - current) * Stiffness;
        double dampingForce = velocity * Damping;
        double accel = force - dampingForce;
        velocity += accel * dt;
        current += velocity * dt;
    }

    public void Stop()
    {
        if (_isRunning)
        {
            _isRunning = false;
            CompositionTarget.Rendering -= OnRender;
            _clock.Stop();
        }
    }
}
