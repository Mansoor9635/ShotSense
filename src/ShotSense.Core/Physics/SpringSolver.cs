namespace ShotSense.Core.Physics;

public readonly record struct SpringConfig(double Stiffness, double Damping, double Mass = 1.0)
{
    /// <summary>Taut, energetic floating toolbar pop-in with subtle satisfying overshoot.</summary>
    public static readonly SpringConfig FloatingToolbar = new(Stiffness: 420, Damping: 26, Mass: 1.0);

    /// <summary>Expressive bouncy pop for pinned captures and badges.</summary>
    public static readonly SpringConfig Bouncy = new(Stiffness: 360, Damping: 19, Mass: 1.0);

    /// <summary>Ultra-responsive snappy micro-interaction spring for icon hovers & selection handles.</summary>
    public static readonly SpringConfig Snappy = new(Stiffness: 580, Damping: 34, Mass: 1.0);

    /// <summary>Smooth critically-damped glide with zero overshoot.</summary>
    public static readonly SpringConfig Gentle = new(Stiffness: 240, Damping: 31, Mass: 1.0);
}

/// <summary>
/// Semi-implicit symplectic damped harmonic oscillator (sub-stepped for unconditional stability across variable frame rates).
/// Preserves instantaneous velocity when targets change mid-flight.
/// </summary>
public sealed class SpringSolver
{
    public double Value { get; private set; }
    public double Target { get; private set; }
    public double Velocity { get; private set; }
    public SpringConfig Config { get; set; }
    public double PositionTolerance { get; set; } = 0.0015;
    public double VelocityTolerance { get; set; } = 0.005;

    public bool IsSettled =>
        Math.Abs(Value - Target) <= PositionTolerance &&
        Math.Abs(Velocity) <= VelocityTolerance;

    public SpringSolver(double initialValue, SpringConfig? config = null)
    {
        Value = initialValue;
        Target = initialValue;
        Config = config ?? SpringConfig.FloatingToolbar;
    }

    public void SnapTo(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }

    public void Impulse(double velocityDelta)
    {
        Velocity += velocityDelta;
    }

    public void SetTarget(double target)
    {
        Target = target;
    }

    /// <summary>
    /// Advances the spring simulation by deltaSeconds. Uses fixed sub-steps (max 1/240s) for numerical stability.
    /// </summary>
    public double Step(double deltaSeconds)
    {
        if (deltaSeconds <= 0)
            return Value;

        // Clamp absurd frame stalls (e.g., debugger pauses or window drags)
        double remaining = Math.Min(deltaSeconds, 0.1);
        const double maxSubStep = 1.0 / 240.0;

        double k = Config.Stiffness;
        double c = Config.Damping;
        double m = Math.Max(0.05, Config.Mass);

        while (remaining > 0)
        {
            double dt = Math.Min(remaining, maxSubStep);
            double displacement = Value - Target;
            double force = -k * displacement - c * Velocity;
            double accel = force / m;

            // Symplectic Euler integration
            Velocity += accel * dt;
            Value += Velocity * dt;
            remaining -= dt;
        }

        if (IsSettled)
        {
            Value = Target;
            Velocity = 0;
        }

        return Value;
    }
}
