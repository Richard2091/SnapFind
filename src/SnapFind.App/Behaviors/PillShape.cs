using System.Windows;
using System.Windows.Controls;

namespace SnapFind.App.Behaviors;

/// <summary>
/// Keeps a <see cref="Border"/> shaped as a true capsule whatever its content size.
/// </summary>
/// <remarks>
/// WPF resolves horizontal and vertical corner radii independently once they exceed the side length,
/// so an oversized literal such as <c>CornerRadius="99"</c> renders an ellipse rather than a capsule.
/// This derives the radius from the rendered size instead.
/// </remarks>
public static class PillShape
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(PillShape),
        new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsEnabledProperty);
    }

    public static void SetIsEnabled(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsEnabledProperty, value);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Border border)
        {
            return;
        }

        border.SizeChanged -= OnSizeChanged;
        if ((bool)e.NewValue)
        {
            border.SizeChanged += OnSizeChanged;
            Apply(border);
        }
    }

    private static void OnSizeChanged(object sender, SizeChangedEventArgs e) => Apply((Border)sender);

    private static void Apply(Border border)
    {
        double shortSide = Math.Min(border.ActualWidth, border.ActualHeight);
        if (shortSide <= 0)
        {
            return;
        }

        // Border strokes its outline on the centre line of BorderThickness, so the radius is measured
        // there; anything larger gets clamped on the short axis only and the ends turn elliptical.
        Thickness t = border.BorderThickness;
        double stroke = border.ActualWidth < border.ActualHeight ? t.Left : t.Top;
        border.CornerRadius = new CornerRadius(Math.Max(0, (shortSide - stroke) / 2));
    }
}
