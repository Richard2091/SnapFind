using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SnapFind.App.Views;

/// <summary>
/// Attached behavior rendering match ranges in accent color without custom RichTextBox overhead.
/// </summary>
public static class HighlightTextBehavior
{
    private static readonly SolidColorBrush AccentBrush = CreateFrozenBrush(Color.FromRgb(0x60, 0xCD, 0xFF));

    public static readonly DependencyProperty SourceTextProperty =
        DependencyProperty.RegisterAttached(
            "SourceText",
            typeof(string),
            typeof(HighlightTextBehavior),
            new PropertyMetadata(string.Empty, OnHighlightChanged));

    public static readonly DependencyProperty MatchRangesProperty =
        DependencyProperty.RegisterAttached(
            "MatchRanges",
            typeof(object),
            typeof(HighlightTextBehavior),
            new PropertyMetadata(null, OnHighlightChanged));

    public static string GetSourceText(DependencyObject obj) => (string)obj.GetValue(SourceTextProperty);
    public static void SetSourceText(DependencyObject obj, string value) => obj.SetValue(SourceTextProperty, value);

    public static object? GetMatchRanges(DependencyObject obj) => obj.GetValue(MatchRangesProperty);
    public static void SetMatchRanges(DependencyObject obj, object? value) => obj.SetValue(MatchRangesProperty, value);

    private static void OnHighlightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock tb)
        {
            return;
        }

        string text = GetSourceText(tb) ?? string.Empty;
        int[][]? ranges = GetMatchRanges(tb) as int[][];

        tb.Inlines.Clear();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (ranges is null || ranges.Length == 0)
        {
            tb.Inlines.Add(new Run(text));
            return;
        }

        int cursor = 0;
        foreach (int[] pair in ranges)
        {
            if (pair.Length < 2) continue;
            int start = Math.Clamp(pair[0], cursor, text.Length);
            int end = Math.Clamp(pair[1], start, text.Length);
            if (end <= start) continue;

            if (start > cursor)
            {
                tb.Inlines.Add(new Run(text[cursor..start]));
            }

            tb.Inlines.Add(new Run(text[start..end])
            {
                Foreground = AccentBrush,
                FontWeight = FontWeights.SemiBold
            });

            cursor = end;
        }

        if (cursor < text.Length)
        {
            tb.Inlines.Add(new Run(text[cursor..]));
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
