using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SnapFind.App.Motion;

/// <summary>
/// Attached behaviours for elements that come and go:
/// <list type="bullet">
/// <item><c>Reveal.IsShown</c> replaces a Visibility binding with a fade + short slide.</item>
/// <item><c>Reveal.StaggerChildren</c> cascades a panel's children in whenever the panel becomes visible.</item>
/// </list>
/// </summary>
public static class Reveal
{
    private static readonly TimeSpan StaggerStep = TimeSpan.FromMilliseconds(28);
    private const int StaggerMaxSteps = 9;

    public static readonly DependencyProperty IsShownProperty =
        DependencyProperty.RegisterAttached(
            "IsShown",
            typeof(bool),
            typeof(Reveal),
            new PropertyMetadata(false, OnIsShownChanged));

    public static readonly DependencyProperty OffsetXProperty =
        DependencyProperty.RegisterAttached("OffsetX", typeof(double), typeof(Reveal), new PropertyMetadata(0.0));

    public static readonly DependencyProperty OffsetYProperty =
        DependencyProperty.RegisterAttached("OffsetY", typeof(double), typeof(Reveal), new PropertyMetadata(6.0));

    public static readonly DependencyProperty StaggerChildrenProperty =
        DependencyProperty.RegisterAttached(
            "StaggerChildren",
            typeof(bool),
            typeof(Reveal),
            new PropertyMetadata(false, OnStaggerChildrenChanged));

    public static bool GetIsShown(DependencyObject element) => (bool)element.GetValue(IsShownProperty);
    public static void SetIsShown(DependencyObject element, bool value) => element.SetValue(IsShownProperty, value);

    public static double GetOffsetX(DependencyObject element) => (double)element.GetValue(OffsetXProperty);
    public static void SetOffsetX(DependencyObject element, double value) => element.SetValue(OffsetXProperty, value);

    public static double GetOffsetY(DependencyObject element) => (double)element.GetValue(OffsetYProperty);
    public static void SetOffsetY(DependencyObject element, double value) => element.SetValue(OffsetYProperty, value);

    public static bool GetStaggerChildren(DependencyObject element) => (bool)element.GetValue(StaggerChildrenProperty);
    public static void SetStaggerChildren(DependencyObject element, bool value) => element.SetValue(StaggerChildrenProperty, value);

    private static void OnIsShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        bool show = (bool)e.NewValue;
        int generation = Animator.NextGeneration(element);
        bool animate = MotionTokens.IsEnabled && element.IsLoaded && IsAncestorVisible(element);

        if (!animate)
        {
            element.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Animator.Settle(element, UIElement.OpacityProperty, 1);
            Animator.SettleTransforms(Animator.EnsureTransforms(element));
            return;
        }

        MotionTransforms? transforms = Animator.EnsureTransforms(element);
        double offsetX = GetOffsetX(element);
        double offsetY = GetOffsetY(element);

        if (show)
        {
            bool wasCollapsed = element.Visibility != Visibility.Visible;
            element.Visibility = Visibility.Visible;

            Animator.Animate(element, UIElement.OpacityProperty, wasCollapsed ? 0 : null, 1, MotionTokens.Fast, MotionTokens.DecelerateMid);
            if (transforms is not null)
            {
                Animator.Animate(transforms.Translate, TranslateTransform.XProperty, wasCollapsed ? offsetX : null, 0, MotionTokens.Gentle, MotionTokens.DecelerateMax);
                Animator.Animate(transforms.Translate, TranslateTransform.YProperty, wasCollapsed ? offsetY : null, 0, MotionTokens.Gentle, MotionTokens.DecelerateMax, () =>
                {
                    if (Animator.IsCurrent(element, generation))
                    {
                        Animator.Settle(element, UIElement.OpacityProperty, 1);
                        Animator.SettleTransforms(transforms);
                    }
                });
            }
        }
        else
        {
            if (element.Visibility != Visibility.Visible) return;

            Animator.Animate(element, UIElement.OpacityProperty, null, 0, MotionTokens.Faster, MotionTokens.AccelerateMin, () =>
            {
                if (!Animator.IsCurrent(element, generation)) return;

                element.Visibility = Visibility.Collapsed;
                Animator.Settle(element, UIElement.OpacityProperty, 1);
                Animator.SettleTransforms(transforms);
            });

            if (transforms is not null)
            {
                Animator.Animate(transforms.Translate, TranslateTransform.XProperty, null, offsetX * 0.5, MotionTokens.Faster, MotionTokens.AccelerateMin);
                Animator.Animate(transforms.Translate, TranslateTransform.YProperty, null, offsetY * 0.5, MotionTokens.Faster, MotionTokens.AccelerateMin);
            }
        }
    }

    private static bool IsAncestorVisible(FrameworkElement element)
    {
        DependencyObject? parent = element.Parent ?? VisualTreeHelper.GetParent(element);
        return parent is UIElement ui ? ui.IsVisible : element.IsVisible;
    }

    private static void OnStaggerChildrenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Panel panel) return;

        panel.IsVisibleChanged -= OnStaggerPanelVisibleChanged;
        if ((bool)e.NewValue)
        {
            panel.IsVisibleChanged += OnStaggerPanelVisibleChanged;
        }
    }

    private static void OnStaggerPanelVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is Panel panel && (bool)e.NewValue)
        {
            PlayStagger(panel);
        }
    }

    /// <summary>Cascades the visible children of <paramref name="panel"/> in from slightly below.</summary>
    public static void PlayStagger(Panel panel)
    {
        if (!MotionTokens.IsEnabled) return;

        int index = 0;
        foreach (UIElement child in panel.Children)
        {
            if (child.Visibility != Visibility.Visible) continue;

            TimeSpan delay = TimeSpan.FromTicks(StaggerStep.Ticks * Math.Min(index, StaggerMaxSteps));
            int generation = Animator.NextGeneration(child);
            MotionTransforms? transforms = Animator.EnsureTransforms(child);

            Animator.AnimateDelayed(child, UIElement.OpacityProperty, 0, 1, delay, MotionTokens.Slow, MotionTokens.DecelerateMid);
            if (transforms is not null)
            {
                Animator.AnimateDelayed(transforms.Translate, TranslateTransform.YProperty, 10, 0, delay, MotionTokens.Slow, MotionTokens.DecelerateMax, () =>
                {
                    if (Animator.IsCurrent(child, generation))
                    {
                        Animator.Settle(child, UIElement.OpacityProperty, 1);
                        Animator.SettleTransforms(transforms);
                    }
                });
            }

            index++;
        }
    }
}
