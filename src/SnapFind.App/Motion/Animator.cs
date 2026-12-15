using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SnapFind.App.Motion;

/// <summary>
/// Low-level helpers shared by the motion behaviours: transform plumbing, per-element generation
/// counters (so a stale "completed" callback never clobbers a newer animation) and settle-to-base.
/// </summary>
internal static class Animator
{
    private static readonly DependencyProperty GenerationProperty =
        DependencyProperty.RegisterAttached("MotionGeneration", typeof(int), typeof(Animator), new PropertyMetadata(0));

    private static readonly DependencyProperty TransformsProperty =
        DependencyProperty.RegisterAttached("MotionTransforms", typeof(MotionTransforms), typeof(Animator), new PropertyMetadata(null));

    public static int NextGeneration(DependencyObject target)
    {
        int next = (int)target.GetValue(GenerationProperty) + 1;
        target.SetValue(GenerationProperty, next);
        return next;
    }

    public static bool IsCurrent(DependencyObject target, int generation)
        => (int)target.GetValue(GenerationProperty) == generation;

    /// <summary>
    /// Returns a Scale+Translate pair owned by the motion system. Elements that already carry a
    /// foreign RenderTransform are left untouched (null is returned and callers fall back to fades).
    /// </summary>
    public static MotionTransforms? EnsureTransforms(UIElement element)
    {
        if (element.GetValue(TransformsProperty) is MotionTransforms existing)
        {
            return existing;
        }

        Transform? current = element.RenderTransform;
        if (current is not null && current != Transform.Identity && !current.Value.IsIdentity)
        {
            return null;
        }

        var scale = new ScaleTransform(1, 1);
        var translate = new TranslateTransform(0, 0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        element.RenderTransform = group;

        var transforms = new MotionTransforms(scale, translate);
        element.SetValue(TransformsProperty, transforms);
        return transforms;
    }

    /// <summary>
    /// Starts a double animation. <paramref name="completed"/> is attached before the clock is
    /// created because WPF snapshots the timeline (handlers included) at BeginAnimation time.
    /// </summary>
    public static void Animate(
        IAnimatable target,
        DependencyProperty property,
        double? from,
        double to,
        Duration duration,
        IEasingFunction? easing,
        Action? completed = null)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EasingFunction = easing,
            FillBehavior = FillBehavior.HoldEnd
        };

        if (completed is not null)
        {
            animation.Completed += (_, _) => completed();
        }

        target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>
    /// Holds <paramref name="from"/> until <paramref name="delay"/> elapses and then eases to
    /// <paramref name="to"/>. Unlike BeginTime this never flashes the base value during the delay.
    /// </summary>
    public static void AnimateDelayed(
        IAnimatable target,
        DependencyProperty property,
        double from,
        double to,
        TimeSpan delay,
        Duration duration,
        IEasingFunction? easing,
        Action? completed = null)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > TimeSpan.Zero)
        {
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(delay)));
        }

        animation.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(delay + duration.TimeSpan), easing));
        if (completed is not null)
        {
            animation.Completed += (_, _) => completed();
        }

        target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Stops any animation on the property and pins its base value.</summary>
    public static void Settle(DependencyObject target, DependencyProperty property, double value)
    {
        target.SetValue(property, value);
        if (target is IAnimatable animatable)
        {
            animatable.BeginAnimation(property, null);
        }
    }

    public static void SettleTransforms(MotionTransforms? transforms)
    {
        if (transforms is null) return;

        Settle(transforms.Scale, ScaleTransform.ScaleXProperty, 1);
        Settle(transforms.Scale, ScaleTransform.ScaleYProperty, 1);
        Settle(transforms.Translate, TranslateTransform.XProperty, 0);
        Settle(transforms.Translate, TranslateTransform.YProperty, 0);
    }
}

internal sealed record MotionTransforms(ScaleTransform Scale, TranslateTransform Translate);
