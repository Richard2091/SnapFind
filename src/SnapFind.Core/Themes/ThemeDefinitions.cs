namespace SnapFind.Core.Themes;

public enum ThemeColorMode
{
    System = 0,
    Light = 1,
    Dark = 2
}

public enum ThemeBackdropStyle
{
    Acrylic = 0,
    Mica = 1
}

/// <summary>
/// Full semantic color palette for a single theme appearance (Light or Dark).
/// </summary>
public sealed record ThemePaletteSpec(
    string WindowBg,
    string SidebarBg,
    string MiniBg,
    string MenuBg,
    string BorderTopLeft,
    string BorderMid,
    string BorderBottomRight,
    string TextPrimary,
    string TextSecondary,
    string TextMuted,
    string Accent,
    string AccentSoftBg,
    string AccentBorder,
    string SelectionBrush,
    string HoverBg,
    string SelectedBg,
    string InputBg,
    string InputBorder,
    string BadgeBg,
    string BadgeBorder,
    string FooterBg,
    string Divider,
    string ScrollThumb,
    string ScrollThumbHover,
    string WarningBg,
    string WarningBorder,
    string WarningText,
    string ToastBg,
    string ToastBorder,
    string ToastText,
    string IconFallback,
    ThemeBackdropStyle Backdrop,
    string? SpecularHighlight = null)
{
    public IReadOnlyDictionary<string, ResultBadgeColors>? ResultBadges { get; init; }
}

public sealed record ResultBadgeColors(string? Foreground, string? Background, string? Border);

/// <summary>
/// A named SnapFind theme carrying paired Light and Dark palettes.
/// </summary>
public sealed record ThemeDefinition(
    string Id,
    string DisplayName,
    ThemePaletteSpec Light,
    ThemePaletteSpec Dark)
{
    /// <summary>Optional one-line description shown in the Settings Center theme picker.</summary>
    public string? Description { get; init; }

    /// <summary>True for themes loaded from <c>themes/&lt;id&gt;/theme.json</c>.</summary>
    public bool IsUserDefined { get; init; }

    /// <summary>Full path of the <c>theme.json</c> a user theme was loaded from.</summary>
    public string? SourcePath { get; init; }

    /// <summary>Layout metrics declared by a user theme (parsed and validated; not yet consumed by the UI).</summary>
    public ThemeMetrics? Metrics { get; init; }

    public (ThemePaletteSpec Palette, bool IsDark) Resolve(ThemeColorMode mode, bool systemIsDark)
    {
        bool isDark = mode switch
        {
            ThemeColorMode.Light => false,
            ThemeColorMode.Dark => true,
            _ => systemIsDark
        };

        return (isDark ? Dark : Light, isDark);
    }
}

public static class BuiltInThemes
{
    public const string DefaultThemeId = "obsidian-fluent";

    public static IReadOnlyList<ThemeDefinition> All { get; } =
    [
        new ThemeDefinition(
            Id: DefaultThemeId,
            DisplayName: "曜石蓝",
            Light: new ThemePaletteSpec(
                WindowBg: "#FBFFFFFF",
                SidebarBg: "#FBF8FAFC",
                MiniBg: "#FBFFFFFF",
                MenuBg: "#FDFFFFFF",
                BorderTopLeft: "#FFFFFFFF",
                BorderMid: "#2A64748B",
                BorderBottomRight: "#4264748B",
                TextPrimary: "#0F172A",
                TextSecondary: "#475569",
                TextMuted: "#64748B",
                Accent: "#0067C0",
                AccentSoftBg: "#180067C0",
                AccentBorder: "#4D0067C0",
                SelectionBrush: "#330067C0",
                HoverBg: "#0D0F172A",
                SelectedBg: "#1E0067C0",
                InputBg: "#080F172A",
                InputBorder: "#1C0F172A",
                BadgeBg: "#140067C0",
                BadgeBorder: "#2E0067C0",
                FooterBg: "#070F172A",
                Divider: "#140F172A",
                ScrollThumb: "#2E0F172A",
                ScrollThumbHover: "#500F172A",
                WarningBg: "#1CD97706",
                WarningBorder: "#36D97706",
                WarningText: "#92400E",
                ToastBg: "#180067C0",
                ToastBorder: "#380067C0",
                ToastText: "#0F172A",
                IconFallback: "#2563EB",
                Backdrop: ThemeBackdropStyle.Acrylic),
            Dark: new ThemePaletteSpec(
                WindowBg: "#F5141822",
                SidebarBg: "#F5141822",
                MiniBg: "#F5141822",
                MenuBg: "#FA141822",
                BorderTopLeft: "#48FFFFFF",
                BorderMid: "#1EFFFFFF",
                BorderBottomRight: "#26FFFFFF",
                TextPrimary: "#F8FAFC",
                TextSecondary: "#94A3B8",
                TextMuted: "#64748B",
                Accent: "#60CDFF",
                AccentSoftBg: "#1E60CDFF",
                AccentBorder: "#4860CDFF",
                SelectionBrush: "#4460CDFF",
                HoverBg: "#12FFFFFF",
                SelectedBg: "#2860CDFF",
                InputBg: "#0EFFFFFF",
                InputBorder: "#1EFFFFFF",
                BadgeBg: "#1860CDFF",
                BadgeBorder: "#3460CDFF",
                FooterBg: "#0A000000",
                Divider: "#18FFFFFF",
                ScrollThumb: "#36FFFFFF",
                ScrollThumbHover: "#58FFFFFF",
                WarningBg: "#1AF59E0B",
                WarningBorder: "#32F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#2660CDFF",
                ToastBorder: "#4860CDFF",
                ToastText: "#F1F5F9",
                IconFallback: "#7AA2D6",
                Backdrop: ThemeBackdropStyle.Acrylic)),

        new ThemeDefinition(
            Id: "win11-mica",
            DisplayName: "柔和云母",
            Light: new ThemePaletteSpec(
                WindowBg: "#FBF5F6FA",
                SidebarBg: "#FBF3F4F8",
                MiniBg: "#FBF5F6FA",
                MenuBg: "#FDF7F8FA",
                BorderTopLeft: "#E6FFFFFF",
                BorderMid: "#2A64748B",
                BorderBottomRight: "#4064748B",
                TextPrimary: "#111827",
                TextSecondary: "#4B5563",
                TextMuted: "#6B7280",
                Accent: "#4F46E5",
                AccentSoftBg: "#1A4F46E5",
                AccentBorder: "#4D4F46E5",
                SelectionBrush: "#334F46E5",
                HoverBg: "#0D111827",
                SelectedBg: "#1D4F46E5",
                InputBg: "#08111827",
                InputBorder: "#1C111827",
                BadgeBg: "#144F46E5",
                BadgeBorder: "#2E4F46E5",
                FooterBg: "#07111827",
                Divider: "#14111827",
                ScrollThumb: "#2E111827",
                ScrollThumbHover: "#4C111827",
                WarningBg: "#1CD97706",
                WarningBorder: "#36D97706",
                WarningText: "#92400E",
                ToastBg: "#1A4F46E5",
                ToastBorder: "#3A4F46E5",
                ToastText: "#111827",
                IconFallback: "#4F46E5",
                Backdrop: ThemeBackdropStyle.Mica),
            Dark: new ThemePaletteSpec(
                WindowBg: "#F71B1E28",
                SidebarBg: "#F71B1E28",
                MiniBg: "#F71B1E28",
                MenuBg: "#FB1B1E28",
                BorderTopLeft: "#42FFFFFF",
                BorderMid: "#1CFFFFFF",
                BorderBottomRight: "#26FFFFFF",
                TextPrimary: "#F3F4F6",
                TextSecondary: "#9CA3AF",
                TextMuted: "#6B7280",
                Accent: "#818CF8",
                AccentSoftBg: "#20818CF8",
                AccentBorder: "#48818CF8",
                SelectionBrush: "#44818CF8",
                HoverBg: "#12FFFFFF",
                SelectedBg: "#24818CF8",
                InputBg: "#0EFFFFFF",
                InputBorder: "#1EFFFFFF",
                BadgeBg: "#1A818CF8",
                BadgeBorder: "#36818CF8",
                FooterBg: "#0A000000",
                Divider: "#18FFFFFF",
                ScrollThumb: "#36FFFFFF",
                ScrollThumbHover: "#56FFFFFF",
                WarningBg: "#1AF59E0B",
                WarningBorder: "#32F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#24818CF8",
                ToastBorder: "#46818CF8",
                ToastText: "#E5E7EB",
                IconFallback: "#818CF8",
                Backdrop: ThemeBackdropStyle.Mica)),

        new ThemeDefinition(
            Id: "win10-classic",
            DisplayName: "经典磨砂",
            Light: new ThemePaletteSpec(
                WindowBg: "#F7F3F5F9",
                SidebarBg: "#F7EFF2F7",
                MiniBg: "#F7F3F5F9",
                MenuBg: "#FBF4F6FA",
                BorderTopLeft: "#E6FFFFFF",
                BorderMid: "#2E64748B",
                BorderBottomRight: "#45475569",
                TextPrimary: "#1A202C",
                TextSecondary: "#4A5568",
                TextMuted: "#718096",
                Accent: "#0078D4",
                AccentSoftBg: "#1A0078D4",
                AccentBorder: "#4D0078D4",
                SelectionBrush: "#330078D4",
                HoverBg: "#0F1A202C",
                SelectedBg: "#200078D4",
                InputBg: "#081A202C",
                InputBorder: "#1E1A202C",
                BadgeBg: "#140078D4",
                BadgeBorder: "#2E0078D4",
                FooterBg: "#081A202C",
                Divider: "#141A202C",
                ScrollThumb: "#2E1A202C",
                ScrollThumbHover: "#4E1A202C",
                WarningBg: "#1CD97706",
                WarningBorder: "#36D97706",
                WarningText: "#92400E",
                ToastBg: "#180078D4",
                ToastBorder: "#380078D4",
                ToastText: "#1A202C",
                IconFallback: "#0078D4",
                Backdrop: ThemeBackdropStyle.Acrylic),
            Dark: new ThemePaletteSpec(
                WindowBg: "#F2151921",
                SidebarBg: "#F4151921",
                MiniBg: "#F4151921",
                MenuBg: "#F8151921",
                BorderTopLeft: "#40FFFFFF",
                BorderMid: "#1BFFFFFF",
                BorderBottomRight: "#26FFFFFF",
                TextPrimary: "#F7FAFC",
                TextSecondary: "#A0AEC0",
                TextMuted: "#718096",
                Accent: "#38BDF8",
                AccentSoftBg: "#1E38BDF8",
                AccentBorder: "#4438BDF8",
                SelectionBrush: "#4438BDF8",
                HoverBg: "#12FFFFFF",
                SelectedBg: "#2438BDF8",
                InputBg: "#0EFFFFFF",
                InputBorder: "#1EFFFFFF",
                BadgeBg: "#1838BDF8",
                BadgeBorder: "#3438BDF8",
                FooterBg: "#0A000000",
                Divider: "#18FFFFFF",
                ScrollThumb: "#38FFFFFF",
                ScrollThumbHover: "#58FFFFFF",
                WarningBg: "#1AF59E0B",
                WarningBorder: "#32F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#2438BDF8",
                ToastBorder: "#4638BDF8",
                ToastText: "#EDF2F7",
                IconFallback: "#63B3ED",
                Backdrop: ThemeBackdropStyle.Acrylic)),

        new ThemeDefinition(
            Id: "liquid-glass",
            DisplayName: "液态玻璃",
            Light: new ThemePaletteSpec(
                WindowBg: "#EEF0F8FF",
                SidebarBg: "#F0EEF6FC",
                MiniBg: "#F0F2F9FF",
                MenuBg: "#F6F4FAFF",
                BorderTopLeft: "#FFFFFFFF",
                BorderMid: "#587DD3FC",
                BorderBottomRight: "#6638BDF8",
                TextPrimary: "#0C192C",
                TextSecondary: "#3E546D",
                TextMuted: "#64748B",
                Accent: "#0284C7",
                AccentSoftBg: "#1C0284C7",
                AccentBorder: "#4D0284C7",
                SelectionBrush: "#330284C7",
                HoverBg: "#100C192C",
                SelectedBg: "#220284C7",
                InputBg: "#0A0C192C",
                InputBorder: "#240284C7",
                BadgeBg: "#160284C7",
                BadgeBorder: "#360284C7",
                FooterBg: "#080C192C",
                Divider: "#180C192C",
                ScrollThumb: "#300C192C",
                ScrollThumbHover: "#500C192C",
                WarningBg: "#1CD97706",
                WarningBorder: "#36D97706",
                WarningText: "#92400E",
                ToastBg: "#1C0284C7",
                ToastBorder: "#400284C7",
                ToastText: "#0C192C",
                IconFallback: "#0EA5E9",
                Backdrop: ThemeBackdropStyle.Acrylic),
            Dark: new ThemePaletteSpec(
                WindowBg: "#E60F172A",
                SidebarBg: "#EB0F172A",
                MiniBg: "#EB0F172A",
                MenuBg: "#F20F172A",
                BorderTopLeft: "#64FFFFFF",
                BorderMid: "#3838BDF8",
                BorderBottomRight: "#407DD3FC",
                TextPrimary: "#F0F9FF",
                TextSecondary: "#94A3B8",
                TextMuted: "#64748B",
                Accent: "#38BDF8",
                AccentSoftBg: "#2038BDF8",
                AccentBorder: "#4A38BDF8",
                SelectionBrush: "#4438BDF8",
                HoverBg: "#14FFFFFF",
                SelectedBg: "#2838BDF8",
                InputBg: "#10FFFFFF",
                InputBorder: "#2C38BDF8",
                BadgeBg: "#1C38BDF8",
                BadgeBorder: "#3C38BDF8",
                FooterBg: "#0C000000",
                Divider: "#1AFFFFFF",
                ScrollThumb: "#3CFFFFFF",
                ScrollThumbHover: "#5EFFFFFF",
                WarningBg: "#1AF59E0B",
                WarningBorder: "#32F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#2838BDF8",
                ToastBorder: "#4838BDF8",
                ToastText: "#E0F2FE",
                IconFallback: "#38BDF8",
                Backdrop: ThemeBackdropStyle.Acrylic))
    ];

    public static ThemeDefinition GetById(string? id) => TryGetById(id) ?? All[0];

    /// <summary>The built-in theme with this ID (case-insensitive), or null.</summary>
    public static ThemeDefinition? TryGetById(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            string trimmed = id.Trim();
            foreach (ThemeDefinition theme in All)
            {
                if (string.Equals(theme.Id, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return theme;
                }
            }
        }

        return null;
    }

    public static bool IsBuiltIn(string? id) => TryGetById(id) is not null;
}
