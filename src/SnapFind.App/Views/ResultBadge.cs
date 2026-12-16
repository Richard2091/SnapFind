using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SnapFind.App.Views;

public sealed record ResultBadgeBrushes(Brush Foreground, Brush Background, Brush Border)
{
    public static ResultBadgeBrushes Resolve(IReadOnlyDictionary<string, ResultBadgeBrushes> brushes, string kind)
    {
        ArgumentNullException.ThrowIfNull(brushes);
        ArgumentNullException.ThrowIfNull(kind);
        if (brushes.TryGetValue(kind, out ResultBadgeBrushes? match)) return match;
        if (kind.StartsWith("type:", StringComparison.OrdinalIgnoreCase)) return brushes["file"];
        return brushes[kind.StartsWith("plugin:", StringComparison.OrdinalIgnoreCase) ? "plugin" : "unknown"];
    }
}

/// <summary>列表复用或主题热更新时，按类型标识重新选取标签画刷。</summary>
public static class ResultBadge
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(string), typeof(ResultBadge), new PropertyMetadata(null, OnChanged));

    private static readonly DependencyProperty PaletteProperty = DependencyProperty.RegisterAttached(
        "Palette", typeof(IReadOnlyDictionary<string, ResultBadgeBrushes>), typeof(ResultBadge),
        new PropertyMetadata(null, OnChanged));

    public static string? GetKind(DependencyObject element) => (string?)element.GetValue(KindProperty);
    public static void SetKind(DependencyObject element, string? value) => element.SetValue(KindProperty, value);

    private static void OnChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Border border) return;
        if (e.Property == KindProperty && border.ReadLocalValue(PaletteProperty) == DependencyProperty.UnsetValue)
        {
            border.SetResourceReference(PaletteProperty, "SfResultBadges");
        }

        if (border.GetValue(PaletteProperty) is not IReadOnlyDictionary<string, ResultBadgeBrushes> palette) return;
        ResultBadgeBrushes brushes = ResultBadgeBrushes.Resolve(palette, GetKind(border) ?? "unknown");
        border.Background = brushes.Background;
        border.BorderBrush = brushes.Border;
        TextElement.SetForeground(border, brushes.Foreground);
    }
}
