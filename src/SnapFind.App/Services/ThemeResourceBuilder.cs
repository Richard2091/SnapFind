using System.Windows;
using System.Windows.Media;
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
        dict["SfAccentSoftBgBrush"] = CreateFrozenBrush(p.AccentSoftBg);
        dict["SfAccentBorderBrush"] = CreateFrozenBrush(p.AccentBorder);
        dict["SfSelectionBrush"] = CreateFrozenBrush(p.SelectionBrush);
        dict["SfHoverBrush"] = CreateFrozenBrush(p.HoverBg);
        dict["SfSelectedBrush"] = CreateFrozenBrush(p.SelectedBg);
        dict["SfInputBgBrush"] = CreateFrozenBrush(p.InputBg);
        dict["SfInputBorderBrush"] = CreateFrozenBrush(p.InputBorder);
        dict["SfBadgeBgBrush"] = CreateFrozenBrush(p.BadgeBg);
        dict["SfBadgeBorderBrush"] = CreateFrozenBrush(p.BadgeBorder);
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
        dict["SfShadowColor"] = ParseColor(isDark ? "#6B000000" : "#2E0F172A");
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
