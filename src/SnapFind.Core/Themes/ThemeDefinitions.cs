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
    ThemeBackdropStyle Backdrop);

/// <summary>
/// A named SnapFind theme carrying paired Light and Dark palettes.
/// </summary>
public sealed record ThemeDefinition(
    string Id,
    string DisplayName,
    ThemePaletteSpec Light,
    ThemePaletteSpec Dark)
{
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
            DisplayName: "Obsidian Fluent",
            Light: new ThemePaletteSpec(
                WindowBg: "#D8F8FAFC",
                SidebarBg: "#E4F4F6FA",
                MiniBg: "#E4F6F8FC",
                MenuBg: "#EAF8FAFC",
                BorderTopLeft: "#FFFFFFFF",
                BorderMid: "#3894A3B8",
                BorderBottomRight: "#4D64748B",
                TextPrimary: "#0F172A",
                TextSecondary: "#475569",
                TextMuted: "#64748B",
                Accent: "#0067C0",
                AccentSoftBg: "#160067C0",
                AccentBorder: "#380067C0",
                SelectionBrush: "#330067C0",
                HoverBg: "#0D0F172A",
                SelectedBg: "#180067C0",
                InputBg: "#0A0F172A",
                InputBorder: "#1E0F172A",
                BadgeBg: "#140067C0",
                BadgeBorder: "#2E0067C0",
                FooterBg: "#080F172A",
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
                WindowBg: "#AA12151D",
                SidebarBg: "#B812151D",
                MiniBg: "#B812151D",
                MenuBg: "#C012151D",
                BorderTopLeft: "#38FFFFFF",
                BorderMid: "#14FFFFFF",
                BorderBottomRight: "#26FFFFFF",
                TextPrimary: "#F8FAFC",
                TextSecondary: "#8A94A6",
                TextMuted: "#64748B",
                Accent: "#60CDFF",
                AccentSoftBg: "#1860CDFF",
                AccentBorder: "#3860CDFF",
                SelectionBrush: "#4460CDFF",
                HoverBg: "#12FFFFFF",
                SelectedBg: "#1EFFFFFF",
                InputBg: "#12FFFFFF",
                InputBorder: "#1AFFFFFF",
                BadgeBg: "#1860CDFF",
                BadgeBorder: "#2E60CDFF",
                FooterBg: "#08FFFFFF",
                Divider: "#14FFFFFF",
                ScrollThumb: "#38FFFFFF",
                ScrollThumbHover: "#58FFFFFF",
                WarningBg: "#16F59E0B",
                WarningBorder: "#28F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#2260CDFF",
                ToastBorder: "#4060CDFF",
                ToastText: "#E2E8F0",
                IconFallback: "#7AA2D6",
                Backdrop: ThemeBackdropStyle.Acrylic)),

        new ThemeDefinition(
            Id: "win11-mica",
            DisplayName: "Win11 Mica",
            Light: new ThemePaletteSpec(
                WindowBg: "#DFF5F5F7",
                SidebarBg: "#E6F3F4F6",
                MiniBg: "#E8F5F5F7",
                MenuBg: "#ECF5F5F7",
                BorderTopLeft: "#CCFFFFFF",
                BorderMid: "#2A94A3B8",
                BorderBottomRight: "#4064748B",
                TextPrimary: "#111827",
                TextSecondary: "#4B5563",
                TextMuted: "#6B7280",
                Accent: "#2563EB",
                AccentSoftBg: "#182563EB",
                AccentBorder: "#382563EB",
                SelectionBrush: "#332563EB",
                HoverBg: "#0C111827",
                SelectedBg: "#172563EB",
                InputBg: "#09111827",
                InputBorder: "#1C111827",
                BadgeBg: "#142563EB",
                BadgeBorder: "#2E2563EB",
                FooterBg: "#07111827",
                Divider: "#14111827",
                ScrollThumb: "#2E111827",
                ScrollThumbHover: "#4C111827",
                WarningBg: "#1CD97706",
                WarningBorder: "#36D97706",
                WarningText: "#92400E",
                ToastBg: "#1A2563EB",
                ToastBorder: "#3A2563EB",
                ToastText: "#111827",
                IconFallback: "#3B82F6",
                Backdrop: ThemeBackdropStyle.Mica),
            Dark: new ThemePaletteSpec(
                WindowBg: "#CC1C1E26",
                SidebarBg: "#D41C1E26",
                MiniBg: "#D41C1E26",
                MenuBg: "#DC1C1E26",
                BorderTopLeft: "#32FFFFFF",
                BorderMid: "#14FFFFFF",
                BorderBottomRight: "#22FFFFFF",
                TextPrimary: "#F3F4F6",
                TextSecondary: "#9CA3AF",
                TextMuted: "#6B7280",
                Accent: "#818CF8",
                AccentSoftBg: "#1A818CF8",
                AccentBorder: "#3A818CF8",
                SelectionBrush: "#44818CF8",
                HoverBg: "#10FFFFFF",
                SelectedBg: "#1D818CF8",
                InputBg: "#10FFFFFF",
                InputBorder: "#1AFFFFFF",
                BadgeBg: "#1A818CF8",
                BadgeBorder: "#32818CF8",
                FooterBg: "#08FFFFFF",
                Divider: "#14FFFFFF",
                ScrollThumb: "#36FFFFFF",
                ScrollThumbHover: "#56FFFFFF",
                WarningBg: "#16F59E0B",
                WarningBorder: "#28F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#22818CF8",
                ToastBorder: "#40818CF8",
                ToastText: "#E5E7EB",
                IconFallback: "#818CF8",
                Backdrop: ThemeBackdropStyle.Mica)),

        new ThemeDefinition(
            Id: "win10-classic",
            DisplayName: "Win10 Acrylic",
            Light: new ThemePaletteSpec(
                WindowBg: "#E0F2F4F8",
                SidebarBg: "#E8EFF2F7",
                MiniBg: "#E8F2F4F8",
                MenuBg: "#EEF2F4F8",
                BorderTopLeft: "#E6FFFFFF",
                BorderMid: "#30718096",
                BorderBottomRight: "#454A5568",
                TextPrimary: "#1A202C",
                TextSecondary: "#4A5568",
                TextMuted: "#718096",
                Accent: "#0078D4",
                AccentSoftBg: "#180078D4",
                AccentBorder: "#380078D4",
                SelectionBrush: "#330078D4",
                HoverBg: "#0D1A202C",
                SelectedBg: "#1A0078D4",
                InputBg: "#0A1A202C",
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
                WindowBg: "#C4161A22",
                SidebarBg: "#CC161A22",
                MiniBg: "#CC161A22",
                MenuBg: "#D4161A22",
                BorderTopLeft: "#34FFFFFF",
                BorderMid: "#14FFFFFF",
                BorderBottomRight: "#24FFFFFF",
                TextPrimary: "#F7FAFC",
                TextSecondary: "#A0AEC0",
                TextMuted: "#718096",
                Accent: "#4CC2FF",
                AccentSoftBg: "#184CC2FF",
                AccentBorder: "#384CC2FF",
                SelectionBrush: "#444CC2FF",
                HoverBg: "#12FFFFFF",
                SelectedBg: "#1EFFFFFF",
                InputBg: "#12FFFFFF",
                InputBorder: "#1AFFFFFF",
                BadgeBg: "#184CC2FF",
                BadgeBorder: "#304CC2FF",
                FooterBg: "#08FFFFFF",
                Divider: "#14FFFFFF",
                ScrollThumb: "#38FFFFFF",
                ScrollThumbHover: "#58FFFFFF",
                WarningBg: "#16F59E0B",
                WarningBorder: "#28F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#224CC2FF",
                ToastBorder: "#404CC2FF",
                ToastText: "#EDF2F7",
                IconFallback: "#63B3ED",
                Backdrop: ThemeBackdropStyle.Acrylic)),

        new ThemeDefinition(
            Id: "liquid-glass",
            DisplayName: "Liquid Glass",
            Light: new ThemePaletteSpec(
                WindowBg: "#CEF4F9FD",
                SidebarBg: "#D8EFF6FB",
                MiniBg: "#DAF4F9FD",
                MenuBg: "#E2F4F9FD",
                BorderTopLeft: "#FFFFFFFF",
                BorderMid: "#50BAE6FD",
                BorderBottomRight: "#557DD3FC",
                TextPrimary: "#0C192C",
                TextSecondary: "#3E546D",
                TextMuted: "#64748B",
                Accent: "#0284C7",
                AccentSoftBg: "#180284C7",
                AccentBorder: "#380284C7",
                SelectionBrush: "#330284C7",
                HoverBg: "#0F0C192C",
                SelectedBg: "#1A0284C7",
                InputBg: "#0A0C192C",
                InputBorder: "#220284C7",
                BadgeBg: "#160284C7",
                BadgeBorder: "#340284C7",
                FooterBg: "#080C192C",
                Divider: "#160C192C",
                ScrollThumb: "#300C192C",
                ScrollThumbHover: "#500C192C",
                WarningBg: "#1CD97706",
                WarningBorder: "#36D97706",
                WarningText: "#92400E",
                ToastBg: "#1A0284C7",
                ToastBorder: "#3C0284C7",
                ToastText: "#0C192C",
                IconFallback: "#0EA5E9",
                Backdrop: ThemeBackdropStyle.Acrylic),
            Dark: new ThemePaletteSpec(
                WindowBg: "#9E0E1726",
                SidebarBg: "#AC0E1726",
                MiniBg: "#AC0E1726",
                MenuBg: "#B80E1726",
                BorderTopLeft: "#48FFFFFF",
                BorderMid: "#1E38BDF8",
                BorderBottomRight: "#30FFFFFF",
                TextPrimary: "#F0F9FF",
                TextSecondary: "#94A3B8",
                TextMuted: "#64748B",
                Accent: "#38BDF8",
                AccentSoftBg: "#1C38BDF8",
                AccentBorder: "#3E38BDF8",
                SelectionBrush: "#4438BDF8",
                HoverBg: "#14FFFFFF",
                SelectedBg: "#2238BDF8",
                InputBg: "#12FFFFFF",
                InputBorder: "#2438BDF8",
                BadgeBg: "#1A38BDF8",
                BadgeBorder: "#3838BDF8",
                FooterBg: "#08FFFFFF",
                Divider: "#16FFFFFF",
                ScrollThumb: "#3CFFFFFF",
                ScrollThumbHover: "#5EFFFFFF",
                WarningBg: "#16F59E0B",
                WarningBorder: "#28F59E0B",
                WarningText: "#FDE68A",
                ToastBg: "#2438BDF8",
                ToastBorder: "#4438BDF8",
                ToastText: "#E0F2FE",
                IconFallback: "#38BDF8",
                Backdrop: ThemeBackdropStyle.Acrylic))
    ];

    public static ThemeDefinition GetById(string? id)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            foreach (ThemeDefinition theme in All)
            {
                if (string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    return theme;
                }
            }
        }

        return All[0];
    }
}
