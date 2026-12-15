using System.Windows;
using System.Windows.Media.Animation;

namespace SnapFind.App.Motion;

/// <summary>
/// Soft "breathing" opacity loop for live status dots. The loop only runs while the element is
/// actually visible, so a tray-resident SnapFind never burns frames in the background.
/// </summary>
public static class Pulse
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.RegisterAttached(
            "IsActive",
            typeof(bool),
            typeof(Pulse),
            new PropertyMetadata(false, OnIsActiveChanged));

    public static bool GetIsActive(DependencyObject element) => (bool)element.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject element, bool value) => element.SetValue(IsActiveProperty, value);

    private static void OnIsActiveChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element) return;

        element.IsVisibleChanged -= OnIsVisibleChanged;
        if ((bool)e.NewValue)
        {
            element.IsVisibleChanged += OnIsVisibleChanged;
        }

        Sync(element);
    }

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is UIElement element)
        {
            Sync(element);
        }
    }

    private static void Sync(UIElement element)
    {
        bool run = GetIsActive(element) && element.IsVisible && MotionTokens.IsEnabled;
        if (!run)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            return;
        }

        var loop = new DoubleAnimation(1.0, 0.35, new Duration(TimeSpan.FromMilliseconds(1100)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = MotionTokens.EasyEase
        };
        element.BeginAnimation(UIElement.OpacityProperty, loop);
    }
}
