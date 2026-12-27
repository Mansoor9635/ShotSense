using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using ShotSense.Core.Physics;

namespace ShotSense.App.Rendering;

/// <summary>
/// Display-vsync-synchronized spring animation engine powered by SpringSolver.
/// Animates arbitrary element properties (scale, translation, opacity) with true harmonic overshoot
/// and smooth velocity preservation when interrupted mid-flight.
/// </summary>
public sealed class SpringAnimator
{
    private sealed class Channel
    {
        public required SpringSolver Solver { get; init; }
        public required Action<double> Apply { get; init; }
        public double DelayRemaining { get; set; }
        public Action? OnSettled { get; set; }
    }

    private readonly List<Channel> _channels = [];
    private readonly Stopwatch _clock = new();
    private double _lastSeconds;
    private bool _running;

    public static readonly SpringAnimator Shared = new();

    public void Animate(
        double from,
        double to,
        Action<double> apply,
        SpringConfig? config = null,
        double delaySeconds = 0,
        double initialVelocity = 0,
        Action? onSettled = null)
    {
        if (ShotSense.App.Services.MotionPolicy.ShouldReduceMotion)
        {
            apply(to);
            onSettled?.Invoke();
            return;
        }

        var solver = new SpringSolver(from, config ?? SpringConfig.FloatingToolbar);
        if (Math.Abs(initialVelocity) > 1e-6)
            solver.Impulse(initialVelocity);
        solver.SetTarget(to);

        apply(from);
        _channels.Add(new Channel
        {
            Solver = solver,
            Apply = apply,
            DelayRemaining = Math.Max(0, delaySeconds),
            OnSettled = onSettled
        });
        EnsureRunning();
    }

    /// <summary>
    /// Creates or updates a persistent spring-tracked value on an element (preserves velocity on rapid re-targets).
    /// </summary>
    public SpringTracker CreateTracker(double initial, Action<double> apply, SpringConfig? config = null)
    {
        return new SpringTracker(this, initial, apply, config ?? SpringConfig.FloatingToolbar);
    }

    /// <summary>
    /// Signature ShotSense entrance: pop scale + damped vertical rise + fade-in for floating toolbars & cards.
    /// </summary>
    public void SpringPopIn(FrameworkElement element, double fromScale = 0.76, double offsetY = 22, double delaySeconds = 0, SpringConfig? config = null)
    {
        var scale = EnsureScaleTransform(element);
        var translate = EnsureTranslateTransform(element);
        element.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        var cfg = config ?? SpringConfig.FloatingToolbar;
        Animate(fromScale, 1.0, v => { scale.ScaleX = v; scale.ScaleY = v; }, cfg, delaySeconds);
        Animate(offsetY, 0.0, v => translate.Y = v, cfg, delaySeconds);
        Animate(0.0, 1.0, v => element.Opacity = Math.Clamp(v, 0, 1), SpringConfig.Snappy, delaySeconds);
    }

    public void SpringPopOut(FrameworkElement element, Action? onComplete = null, double toScale = 0.85, double offsetY = 12)
    {
        var scale = EnsureScaleTransform(element);
        var translate = EnsureTranslateTransform(element);
        element.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);

        Animate(scale.ScaleX, toScale, v => { scale.ScaleX = v; scale.ScaleY = v; }, SpringConfig.Snappy);
        Animate(translate.Y, offsetY, v => translate.Y = v, SpringConfig.Snappy);
        Animate(element.Opacity, 0.0, v => element.Opacity = Math.Clamp(v, 0, 1), SpringConfig.Snappy, onSettled: onComplete);
    }

    /// <summary>
    /// Attaches snappy spring hover zoom to toolbar icon buttons.
    /// </summary>
    public void AttachHoverSpring(FrameworkElement element, double hoverScale = 1.13)
    {
        var scale = EnsureScaleTransform(element);
        element.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
        var tracker = CreateTracker(1.0, v => { scale.ScaleX = v; scale.ScaleY = v; }, SpringConfig.Snappy);

        element.MouseEnter += (_, _) => tracker.SetTarget(hoverScale);
        element.MouseLeave += (_, _) => tracker.SetTarget(1.0);
        element.PreviewMouseLeftButtonDown += (_, _) => tracker.SetTarget(0.93);
        element.PreviewMouseLeftButtonUp += (_, _) => tracker.SetTarget(element.IsMouseOver ? hoverScale : 1.0);
    }

    internal void RegisterChannel(SpringSolver solver, Action<double> apply)
    {
        for (int i = 0; i < _channels.Count; i++)
        {
            if (ReferenceEquals(_channels[i].Solver, solver))
            {
                EnsureRunning();
                return;
            }
        }
        _channels.Add(new Channel { Solver = solver, Apply = apply });
        EnsureRunning();
    }

    private void EnsureRunning()
    {
        if (_running) return;
        _running = true;
        _clock.Restart();
        _lastSeconds = 0;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastSeconds;
        _lastSeconds = now;
        if (dt <= 0) dt = 1.0 / 60.0;

        for (int i = _channels.Count - 1; i >= 0; i--)
        {
            var ch = _channels[i];
            if (ch.DelayRemaining > 0)
            {
                ch.DelayRemaining -= dt;
                continue;
            }

            double val = ch.Solver.Step(dt);
            ch.Apply(val);

            if (ch.Solver.IsSettled)
            {
                ch.Apply(ch.Solver.Target);
                var cb = ch.OnSettled;
                _channels.RemoveAt(i);
                cb?.Invoke();
            }
        }

        if (_channels.Count == 0)
        {
            _running = false;
            CompositionTarget.Rendering -= OnRendering;
            _clock.Stop();
        }
    }

    public static (ScaleTransform Scale, TranslateTransform Translate) EnsureTransformGroup(UIElement element)
    {
        if (element.RenderTransform is TransformGroup group &&
            group.Children.Count >= 2 &&
            group.Children[0] is ScaleTransform s &&
            group.Children[1] is TranslateTransform t)
        {
            return (s, t);
        }

        var scale = new ScaleTransform(1, 1);
        var translate = new TranslateTransform(0, 0);
        var tg = new TransformGroup();
        tg.Children.Add(scale);
        tg.Children.Add(translate);
        element.RenderTransform = tg;
        return (scale, translate);
    }

    public static ScaleTransform EnsureScaleTransform(UIElement element) => EnsureTransformGroup(element).Scale;
    public static TranslateTransform EnsureTranslateTransform(UIElement element) => EnsureTransformGroup(element).Translate;
}

public sealed class SpringTracker
{
    private readonly SpringAnimator _animator;
    private readonly SpringSolver _solver;
    private readonly Action<double> _apply;

    public double Value => _solver.Value;
    public double Target => _solver.Target;

    internal SpringTracker(SpringAnimator animator, double initial, Action<double> apply, SpringConfig config)
    {
        _animator = animator;
        _solver = new SpringSolver(initial, config);
        _apply = apply;
        _apply(initial);
    }

    public void SetTarget(double target)
    {
        if (ShotSense.App.Services.MotionPolicy.ShouldReduceMotion)
        {
            SnapTo(target);
            return;
        }
        _solver.SetTarget(target);
        _animator.RegisterChannel(_solver, _apply);
    }

    public void SnapTo(double value)
    {
        _solver.SnapTo(value);
        _apply(value);
    }
}
