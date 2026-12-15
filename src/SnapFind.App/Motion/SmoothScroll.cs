using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SnapFind.App.Motion;

/// <summary>
/// Inertial mouse-wheel scrolling for pixel-based ScrollViewers (settings pages): each notch eases
/// toward an accumulated target instead of jumping 48px at a time.
/// </summary>
public static class SmoothScroll
{
    private const double PixelsPerNotch = 96;

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(SmoothScroll),
            new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty AnimatedOffsetProperty =
        DependencyProperty.RegisterAttached(
            "AnimatedOffset",
            typeof(double),
            typeof(SmoothScroll),
            new PropertyMetadata(0.0, OnAnimatedOffsetChanged));

    private static readonly DependencyProperty TargetOffsetProperty =
        DependencyProperty.RegisterAttached("TargetOffset", typeof(double), typeof(SmoothScroll), new PropertyMetadata(double.NaN));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Instantly returns to the top and drops any in-flight glide.</summary>
    public static void ResetToTop(ScrollViewer viewer)
    {
        viewer.BeginAnimation(AnimatedOffsetProperty, null);
        viewer.SetValue(TargetOffsetProperty, double.NaN);
        viewer.ScrollToVerticalOffset(0);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;

        viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
        if ((bool)e.NewValue)
        {
            viewer.PreviewMouseWheel += OnPreviewMouseWheel;
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer || viewer.ScrollableHeight <= 0) return;
        if (!MotionTokens.IsEnabled || HasNestedScroller(viewer, e.OriginalSource as DependencyObject)) return;

        e.Handled = true;

        double target = (double)viewer.GetValue(TargetOffsetProperty);
        bool animating = !double.IsNaN(target) && viewer.HasAnimatedProperties;
        double start = animating ? target : viewer.VerticalOffset;

        double next = Math.Clamp(start - e.Delta / 120.0 * PixelsPerNotch, 0, viewer.ScrollableHeight);
        if (Math.Abs(next - viewer.VerticalOffset) < 0.5) return;

        viewer.SetValue(TargetOffsetProperty, next);
        Animator.Animate(viewer, AnimatedOffsetProperty, viewer.VerticalOffset, next, MotionTokens.Slow, MotionTokens.DecelerateMax, () =>
        {
            if ((double)viewer.GetValue(TargetOffsetProperty) == next)
            {
                viewer.BeginAnimation(AnimatedOffsetProperty, null);
                viewer.SetValue(TargetOffsetProperty, double.NaN);
            }
        });
    }

    private static void OnAnimatedOffsetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrollViewer viewer && !double.IsNaN((double)viewer.GetValue(TargetOffsetProperty)))
        {
            viewer.ScrollToVerticalOffset((double)e.NewValue);
        }
    }

    /// <summary>Lets inner scrollable lists / text boxes keep the wheel when they can use it.</summary>
    private static bool HasNestedScroller(ScrollViewer outer, DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null && !ReferenceEquals(current, outer))
        {
            if (current is ScrollViewer inner && inner.ScrollableHeight > 0)
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }
}
