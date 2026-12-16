using System.Windows;
using System.Windows.Media;
using SnapFind.App.Views;
using SnapFind.Core.Themes;

namespace SnapFind.App.Services;

/// <summary>
/// Maps a <see cref="ThemePaletteSpec"/> to the frozen brush dictionary every SnapFind surface binds to
/// (<c>{DynamicResource Sf…Brush}</c>). Building never touches live resources, so it doubles as the
/// "can the mapped brushes actually be instantiated" step of theme hot reload.
/// </summary>
public static class ThemeResourceBuilder
{
    public static ResourceDictionary Build(ThemePaletteSpec p, bool isDark)
    {
        ArgumentNullException.ThrowIfNull(p);

        var dict = new ResourceDictionary();
        dict["SfWindowBgBrush"] = CreateFrozenBrush(p.WindowBg);
        dict["SfSidebarBgBrush"] = CreateFrozenBrush(p.SidebarBg);
        dict["SfMiniBgBrush"] = CreateFrozenBrush(p.MiniBg);
        dict["SfMenuBgBrush"] = CreateFrozenBrush(p.MenuBg);
        dict["SfWindowBorderBrush"] = CreateFrozenBorderGradient(p.BorderTopLeft, p.BorderMid, p.BorderBottomRight);
        dict["SfTextPrimaryBrush"] = CreateFrozenBrush(p.TextPrimary);
        dict["SfTextSecondaryBrush"] = CreateFrozenBrush(p.TextSecondary);
        dict["SfTextMutedBrush"] = CreateFrozenBrush(p.TextMuted);
        dict["SfAccentBrush"] = CreateFrozenBrush(p.Accent);
        // WPF-UI looks up this brush dynamically for keyboard focus, including control templates.
        dict["KeyboardFocusBorderColorBrush"] = SystemParameters.HighContrast ? SystemColors.HighlightBrush : dict["SfAccentBrush"];
        dict["SfAccentSoftBgBrush"] = CreateFrozenBrush(p.AccentSoftBg);
        dict["SfAccentBorderBrush"] = CreateFrozenBrush(p.AccentBorder);
        dict["SfSelectionBrush"] = CreateFrozenBrush(p.SelectionBrush);
        dict["SfHoverBrush"] = CreateFrozenBrush(p.HoverBg);
        dict["SfSelectedBrush"] = CreateFrozenBrush(p.SelectedBg);
        dict["SfInputBgBrush"] = CreateFrozenBrush(p.InputBg);
        dict["SfInputBorderBrush"] = CreateFrozenBrush(p.InputBorder);
        dict["SfBadgeBgBrush"] = CreateFrozenBrush(p.BadgeBg);
        dict["SfBadgeBorderBrush"] = CreateFrozenBrush(p.BadgeBorder);
        dict["SfResultBadges"] = BuildResultBadges(p, isDark);
        dict["SfFooterBgBrush"] = CreateFrozenBrush(p.FooterBg);
        dict["SfDividerBrush"] = CreateFrozenBrush(p.Divider);
        dict["SfScrollThumbBrush"] = CreateFrozenBrush(p.ScrollThumb);
        dict["SfScrollThumbHoverBrush"] = CreateFrozenBrush(p.ScrollThumbHover);
        dict["SfWarningBgBrush"] = CreateFrozenBrush(p.WarningBg);
        dict["SfWarningBorderBrush"] = CreateFrozenBrush(p.WarningBorder);
        dict["SfWarningTextBrush"] = CreateFrozenBrush(p.WarningText);
        dict["SfToastBgBrush"] = CreateFrozenBrush(p.ToastBg);
        dict["SfToastBorderBrush"] = CreateFrozenBrush(p.ToastBorder);
        dict["SfToastTextBrush"] = CreateFrozenBrush(p.ToastText);
        dict["SfIconFallbackBrush"] = CreateFrozenBrush(p.IconFallback);

        // Extended modern UI tokens (Cards, Keycaps, Nav Rail, Elevation Shadows, Specular Sheen)
        dict["SfCardBgBrush"] = CreateFrozenBrush(isDark ? "#0DFFFFFF" : "#FFFFFFFF");
        dict["SfCardBorderBrush"] = CreateFrozenBrush(isDark ? "#18FFFFFF" : "#1A0F172A");
        dict["SfNavRailBgBrush"] = CreateFrozenBrush(isDark ? "#1E000000" : "#070F172A");
        dict["SfIconTileBgBrush"] = CreateFrozenBrush(isDark ? "#12FFFFFF" : "#0C0F172A");
        dict["SfKbdBgBrush"] = CreateFrozenBrush(isDark ? "#15FFFFFF" : "#0B0F172A");
        dict["SfKbdBorderBrush"] = CreateFrozenBrush(isDark ? "#26FFFFFF" : "#1C0F172A");
        // Alpha = peak intensity of the soft key shadow (SoftShadowDecorator); it fades to 0 with distance.
        dict["SfShadowColor"] = ParseColor(isDark ? "#6B000000" : "#38000000");
        dict["SfSuccessBrush"] = CreateFrozenBrush(isDark ? "#34D399" : "#059669");
        dict["SfDangerBrush"] = CreateFrozenBrush(isDark ? "#F87171" : "#DC2626");
        dict["SfSpecularSheenBrush"] = CreateSpecularSheenBrush(p.SpecularHighlight ?? (isDark ? "#38FFFFFF" : "#AAFFFFFF"));

        // Motion / detail polish tokens
        dict["SfCardHoverBgBrush"] = CreateFrozenBrush(isDark ? "#14FFFFFF" : "#FFFBFCFE");
        dict["SfCardHoverBorderBrush"] = CreateFrozenBrush(isDark ? "#28FFFFFF" : "#2A0F172A");
        dict["SfKbdEdgeBrush"] = CreateFrozenVerticalGradient(
            isDark ? "#30FFFFFF" : "#160F172A",
            isDark ? "#66000000" : "#380F172A");
        dict["SfAccentGlowColor"] = WithAlpha(ParseColor(p.Accent), isDark ? (byte)0x66 : (byte)0x40);

        // Brand mark (assets/brand): the tile flips with the appearance, the lens takes the theme's ink and the glint its accent.
        dict["SfLogoTileBrush"] = CreateFrozenTwoStopGradient(isDark ? "#1D2638" : "#FFFFFF", isDark ? "#0A0E17" : "#EBEFF5");
        dict["SfLogoEdgeBrush"] = CreateFrozenTwoStopGradient(isDark ? "#24FFFFFF" : "#0D0F172A", isDark ? "#08FFFFFF" : "#1F0F172A");
        dict["SfLogoInkBrush"] = CreateFrozenBrush(p.TextPrimary);
        dict["SfLogoGlintBrush"] = CreateFrozenBrush(p.Accent);
        return dict;
    }

    /// <summary>
    /// Builds both appearances of <paramref name="theme"/> without touching live resources.
    /// Returns false (with a readable reason) if any token cannot become a WPF brush.
    /// </summary>
    public static bool TryValidate(ThemeDefinition theme, out string? error)
    {
        ArgumentNullException.ThrowIfNull(theme);
        try
        {
            _ = Build(theme.Light, isDark: false);
            _ = Build(theme.Dark, isDark: true);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static Dictionary<string, ResultBadgeBrushes> BuildResultBadges(ThemePaletteSpec p, bool dark)
    {
        var result = new Dictionary<string, ResultBadgeBrushes>(StringComparer.OrdinalIgnoreCase);
        void Add(string kind, string lightText, string lightFill, string darkText, string darkFill)
        {
            string text = dark ? darkText : lightText;
            Color color = ParseColor(text);
            var border = new SolidColorBrush(WithAlpha(color, dark ? (byte)0x4C : (byte)0x38));
            border.Freeze();
            result[kind] = new(CreateFrozenBrush(text), CreateFrozenBrush(dark ? darkFill : lightFill), border);
        }

        Add("app",        "#1852A0", "#E8F1FF", "#9CC5FF", "#1C3454");
        Add("folder",     "#834700", "#FFF1D6", "#FFCE80", "#493317");
        Add("image",      "#98365F", "#FDE9F1", "#FFABCD", "#502339");
        Add("video",      "#7030A0", "#F4E9FF", "#DDB3FF", "#402354");
        Add("audio",      "#A12C32", "#FFEAE8", "#FFAAA8", "#522729");
        Add("document",   "#1D586F", "#E3F5FC", "#99DBFA", "#183B4C");
        Add("archive",    "#8D411F", "#FFEDE0", "#FFBA92", "#503022");
        Add("executable", "#405217", "#F1F6D9", "#C3DD86", "#303D1A");
        Add("code",       "#006153", "#DBF5EE", "#80E3CB", "#143E38");
        Add("calc",       "#19633A", "#E1F5E8", "#91E0A6", "#1B402B");
        Add("system",     "#5344A1", "#EDEAFF", "#BCB4FF", "#332D55");
        Add("plugin",     "#175E68", "#DFF5F6", "#8EDCE1", "#163B42");
        Add("file",       "#39526C", "#E9EFF5", "#BDCEE2", "#283746");
        Add("unknown",    "#505660", "#EDEFF2", "#CBD0DA", "#32353C");

        if (p.ResultBadges is not null)
        {
            // 先套用通用颜色，自定义类型未填写的分量可逐项继承。
            foreach ((string key, ResultBadgeColors colors) in p.ResultBadges.OrderBy(x => x.Key.Contains(':')))
            {
                ResultBadgeBrushes parent = ResultBadgeBrushes.Resolve(result, key);
                result[key] = new(
                    colors.Foreground is { } text ? CreateFrozenBrush(text) : parent.Foreground,
                    colors.Background is { } fill ? CreateFrozenBrush(fill) : parent.Background,
                    colors.Border is { } edge ? CreateFrozenBrush(edge) : parent.Border);
            }
        }

        return result;
    }

    private static Color ParseColor(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            throw new FormatException($"颜色值 \"{hex}\" 无法解析为 WPF 颜色", ex);
        }
    }

    private static LinearGradientBrush CreateFrozenVerticalGradient(string topHex, string bottomHex)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            [
                new GradientStop(ParseColor(topHex), 0.0),
                new GradientStop(ParseColor(topHex), 0.55),
                new GradientStop(ParseColor(bottomHex), 1.0)
            ]
        };
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateFrozenTwoStopGradient(string topHex, string bottomHex)
    {
        var brush = new LinearGradientBrush(ParseColor(topHex), ParseColor(bottomHex), new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static LinearGradientBrush CreateSpecularSheenBrush(string highlightHex)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            [
                new GradientStop(Colors.Transparent, 0.0),
                new GradientStop(ParseColor(highlightHex), 0.5),
                new GradientStop(Colors.Transparent, 1.0)
            ]
        };
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush(ParseColor(hex));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush CreateFrozenBorderGradient(string topLeftHex, string midHex, string bottomRightHex)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            [
                new GradientStop(ParseColor(topLeftHex), 0.0),
                new GradientStop(ParseColor(midHex), 0.5),
                new GradientStop(ParseColor(bottomRightHex), 1.0)
            ]
        };
        brush.Freeze();
        return brush;
    }
}
