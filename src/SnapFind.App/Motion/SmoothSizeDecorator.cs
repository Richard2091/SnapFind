using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SnapFind.App.Motion;

/// <summary>
/// Decorator whose height glides to its child's desired height instead of snapping. The child is
/// always arranged at its full size and clipped, so text never re-wraps mid-animation.
/// <see cref="ShrinkDelay"/> briefly holds the current height before collapsing, which absorbs the
/// "empty first batch, full second batch" flicker of incremental search results.
/// </summary>
public sealed class SmoothSizeDecorator : Decorator
{
    public static readonly DependencyProperty AnimatedHeightProperty =
        DependencyProperty.Register(
            nameof(AnimatedHeight),
            typeof(double),
            typeof(SmoothSizeDecorator),
            new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private double _target = double.NaN;
    private bool _snapNext = true;
    private bool _suspended;

    public SmoothSizeDecorator()
    {
        ClipToBounds = true;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    /// <summary>Animated height; NaN means "follow the child exactly".</summary>
    public double AnimatedHeight
    {
        get => (double)GetValue(AnimatedHeightProperty);
        set => SetValue(AnimatedHeightProperty, value);
    }

    public TimeSpan ShrinkDelay { get; set; } = TimeSpan.Zero;

    /// <summary>While true the height follows the child exactly (e.g. during an interactive resize).</summary>
    public bool IsSuspended
    {
        get => _suspended;
        set
        {
            _suspended = value;
            if (value)
            {
                StopAnimation();
            }
        }
    }


    /// <summary>Jumps straight to the child's size on the next layout (e.g. right after Show()).</summary>
    public void SnapToContent()
    {
        _snapNext = true;
        StopAnimation();
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        UIElement? child = Child;
        if (child is null)
        {
            return default;
        }

        child.Measure(new Size(constraint.Width, double.PositiveInfinity));
        double target = Math.Min(child.DesiredSize.Height, constraint.Height);

        if (!_target.Equals(target))
        {
            double previous = _target;
            _target = target;
            OnTargetChanged(previous, target);
        }

        double height = AnimatedHeight;
        if (double.IsNaN(height))
        {
            height = target;
        }

        return new Size(child.DesiredSize.Width, Math.Min(height, constraint.Height));
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(0, 0, arrangeSize.Width, Math.Max(arrangeSize.Height, _target)));
        return arrangeSize;
    }

    private void OnTargetChanged(double previous, double target)
    {
        if (double.IsNaN(previous) || _snapNext || _suspended || !IsVisible || !MotionTokens.IsEnabled)
        {
            StopAnimation();
            return;
        }

        double from = double.IsNaN(AnimatedHeight) ? previous : AnimatedHeight;
        if (Math.Abs(from - target) < 0.5)
        {
            StopAnimation();
            return;
        }

        int generation = Animator.NextGeneration(this);
        void Completed()
        {
            if (Animator.IsCurrent(this, generation))
            {
                StopAnimation();
            }
        }

        // Pin the start value first so the very next measure already reports it.
        SetValue(AnimatedHeightProperty, from);

        double distance = Math.Abs(from - target);
        Duration duration = distance > 160 ? MotionTokens.Slow : MotionTokens.Gentle;

        if (target < from && ShrinkDelay > TimeSpan.Zero)
        {
            Animator.AnimateDelayed(this, AnimatedHeightProperty, from, target, ShrinkDelay, duration, MotionTokens.DecelerateMax, Completed);
        }
        else
        {
            Animator.Animate(this, AnimatedHeightProperty, from, target, duration, MotionTokens.DecelerateMax, Completed);
        }
    }

    private void StopAnimation()
    {
        Animator.NextGeneration(this);
        BeginAnimation(AnimatedHeightProperty, null);
        SetValue(AnimatedHeightProperty, double.NaN);
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue)
        {
            _snapNext = true;
            StopAnimation();
            return;
        }

        // Let the first layouts after becoming visible settle without animating.
        _snapNext = true;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => _snapNext = false);
    }
}
