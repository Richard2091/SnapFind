using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SnapFind.App.Motion;

/// <summary>
/// Entrance / exit choreography for floating surfaces (launcher card, Quick Switch sidebar,
/// mini search, quick menu). Surfaces fade while easing a few pixels and a hair of scale,
/// mirroring how Windows 11 flyouts arrive and leave.
/// </summary>
public static class SurfaceAnimator
{
    /// <summary>Hides the surface instantly so the next Show() never flashes stale pixels.</summary>
    public static void PrepareForShow(FrameworkElement surface)
    {
        Animator.NextGeneration(surface);
        Animator.Settle(surface, UIElement.OpacityProperty, MotionTokens.IsEnabled ? 0 : 1);
        Animator.SettleTransforms(Animator.EnsureTransforms(surface));
    }

    public static void Enter(
        FrameworkElement surface,
        double fromScale = 0.97,
        double offsetX = 0,
        double offsetY = -8,
        Point? origin = null)
    {
        int generation = Animator.NextGeneration(surface);
        MotionTransforms? transforms = Animator.EnsureTransforms(surface);

        if (!MotionTokens.IsEnabled)
        {
            Animator.Settle(surface, UIElement.OpacityProperty, 1);
            Animator.SettleTransforms(transforms);
            return;
        }

        surface.RenderTransformOrigin = origin ?? new Point(0.5, 0.0);

        // Already on screen (e.g. re-summoned mid-exit): continue from wherever it is now.
        bool resume = surface.IsVisible && surface.Opacity > 0.01;

        Animator.Animate(surface, UIElement.OpacityProperty, resume ? null : 0, 1, MotionTokens.Fast, MotionTokens.DecelerateMid);
        if (transforms is not null)
        {
            Animator.Animate(transforms.Scale, ScaleTransform.ScaleXProperty, resume ? null : fromScale, 1, MotionTokens.Gentle, MotionTokens.DecelerateMax);
            Animator.Animate(transforms.Scale, ScaleTransform.ScaleYProperty, resume ? null : fromScale, 1, MotionTokens.Gentle, MotionTokens.DecelerateMax);
            Animator.Animate(transforms.Translate, TranslateTransform.XProperty, resume ? null : offsetX, 0, MotionTokens.Gentle, MotionTokens.DecelerateMax);
            Animator.Animate(transforms.Translate, TranslateTransform.YProperty, resume ? null : offsetY, 0, MotionTokens.Gentle, MotionTokens.DecelerateMax, () =>
            {
                if (Animator.IsCurrent(surface, generation))
                {
                    Animator.Settle(surface, UIElement.OpacityProperty, 1);
                    Animator.SettleTransforms(transforms);
                }
            });
        }
    }

    /// <summary>
    /// Fades the surface out and runs <paramref name="completed"/> afterwards (typically Hide()).
    /// A later <see cref="Enter"/> cancels the pending callback.
    /// </summary>
    public static void Exit(
        FrameworkElement surface,
        Action completed,
        double toScale = 0.985,
        double offsetX = 0,
        double offsetY = -4)
    {
        int generation = Animator.NextGeneration(surface);
        MotionTransforms? transforms = Animator.EnsureTransforms(surface);

        if (!MotionTokens.IsEnabled || !surface.IsVisible)
        {
            completed();
            return;
        }

        Animator.Animate(surface, UIElement.OpacityProperty, null, 0, MotionTokens.Faster, MotionTokens.AccelerateMin, () =>
        {
            if (Animator.IsCurrent(surface, generation))
            {
                completed();
            }
        });

        if (transforms is not null)
        {
            Animator.Animate(transforms.Scale, ScaleTransform.ScaleXProperty, null, toScale, MotionTokens.Faster, MotionTokens.AccelerateMin);
            Animator.Animate(transforms.Scale, ScaleTransform.ScaleYProperty, null, toScale, MotionTokens.Faster, MotionTokens.AccelerateMin);
            Animator.Animate(transforms.Translate, TranslateTransform.XProperty, null, offsetX, MotionTokens.Faster, MotionTokens.AccelerateMin);
            Animator.Animate(transforms.Translate, TranslateTransform.YProperty, null, offsetY, MotionTokens.Faster, MotionTokens.AccelerateMin);
        }
    }

    /// <summary>Restores a fully visible, untransformed surface without animating.</summary>
    public static void Reset(FrameworkElement surface)
    {
        Animator.NextGeneration(surface);
        Animator.Settle(surface, UIElement.OpacityProperty, 1);
        Animator.SettleTransforms(Animator.EnsureTransforms(surface));
    }
}
