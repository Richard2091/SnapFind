using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SnapFind.App.Services;

/// <summary>
/// Manages dynamic Light/Dark resource dictionaries (following Windows theme by default)
/// and notifies windows to refresh native Win10/Win11 DWM backdrops on change.
/// </summary>
public sealed class ThemeManager : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private ResourceDictionary? _activeThemeDictionary;
    private string _currentThemeId = BuiltInThemes.DefaultThemeId;
    private ThemeColorMode _colorMode = ThemeColorMode.System;
    private bool _isDarkMode;
    private SnapFindBackdropKind _backdropKind = SnapFindBackdropKind.Acrylic;
    private bool _initialized;
    private bool _disposed;

    public ThemeManager(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public string CurrentThemeId => _currentThemeId;
    public ThemeColorMode ColorMode => _colorMode;
    public bool IsDarkMode => _isDarkMode;
    public SnapFindBackdropKind BackdropKind => _backdropKind;

    public event Action<bool, SnapFindBackdropKind>? ThemeChanged;

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        ApplyTheme(_currentThemeId, _colorMode, forceNotify: true);
    }

    public void SetTheme(string themeId, ThemeColorMode colorMode)
    {
        ApplyTheme(themeId, colorMode, forceNotify: true);
    }

    public void HandleSystemThemeBroadcast()
    {
        if (_disposed || _colorMode != ThemeColorMode.System)
        {
            return;
        }

        ApplyTheme(_currentThemeId, _colorMode, forceNotify: false);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || _colorMode != ThemeColorMode.System)
        {
            return;
        }

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            _ = _dispatcher.InvokeAsync(() => ApplyTheme(_currentThemeId, _colorMode, forceNotify: false));
        }
    }

    private void ApplyTheme(string themeId, ThemeColorMode colorMode, bool forceNotify)
    {
        ThemeDefinition def = BuiltInThemes.GetById(themeId);
        bool systemIsDark = SystemThemeDetector.IsSystemDarkMode();
        (ThemePaletteSpec palette, bool resolvedIsDark) = def.Resolve(colorMode, systemIsDark);
        SnapFindBackdropKind backdrop = palette.Backdrop == ThemeBackdropStyle.Mica
            ? SnapFindBackdropKind.Mica
            : SnapFindBackdropKind.Acrylic;

        bool changed = forceNotify ||
                       !string.Equals(_currentThemeId, def.Id, StringComparison.OrdinalIgnoreCase) ||
                       _colorMode != colorMode ||
                       _isDarkMode != resolvedIsDark ||
                       _backdropKind != backdrop;

        if (!changed)
        {
            return;
        }

        _currentThemeId = def.Id;
        _colorMode = colorMode;
        _isDarkMode = resolvedIsDark;
        _backdropKind = backdrop;

        ResourceDictionary nextDict = BuildResourceDictionary(palette, resolvedIsDark);
        if (Application.Current is { } app)
        {
            ApplicationThemeManager.Apply(
                resolvedIsDark ? ApplicationTheme.Dark : ApplicationTheme.Light,
                WindowBackdropType.None,
                updateAccent: false);

            var merged = app.Resources.MergedDictionaries;
            if (_activeThemeDictionary is not null)
            {
                _ = merged.Remove(_activeThemeDictionary);
            }

            merged.Add(nextDict);
            _activeThemeDictionary = nextDict;
        }

        ThemeChanged?.Invoke(_isDarkMode, _backdropKind);
    }

    private static ResourceDictionary BuildResourceDictionary(ThemePaletteSpec p, bool isDark)
    {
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
        dict["SfShadowColor"] = (Color)ColorConverter.ConvertFromString(isDark ? "#6B000000" : "#2E0F172A");
        dict["SfSuccessBrush"] = CreateFrozenBrush(isDark ? "#34D399" : "#059669");
        dict["SfDangerBrush"] = CreateFrozenBrush(isDark ? "#F87171" : "#DC2626");
        dict["SfSpecularSheenBrush"] = CreateSpecularSheenBrush(isDark);

        // Motion / detail polish tokens
        dict["SfCardHoverBgBrush"] = CreateFrozenBrush(isDark ? "#14FFFFFF" : "#FFFBFCFE");
        dict["SfCardHoverBorderBrush"] = CreateFrozenBrush(isDark ? "#28FFFFFF" : "#2A0F172A");
        dict["SfKbdEdgeBrush"] = CreateFrozenVerticalGradient(
            isDark ? "#30FFFFFF" : "#160F172A",
            isDark ? "#66000000" : "#380F172A");
        dict["SfAccentGlowColor"] = WithAlpha((Color)ColorConverter.ConvertFromString(p.Accent), isDark ? (byte)0x66 : (byte)0x40);
        return dict;
    }

    private static LinearGradientBrush CreateFrozenVerticalGradient(string topHex, string bottomHex)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            [
                new GradientStop((Color)ColorConverter.ConvertFromString(topHex), 0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString(topHex), 0.55),
                new GradientStop((Color)ColorConverter.ConvertFromString(bottomHex), 1.0)
            ]
        };
        brush.Freeze();
        return brush;
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static LinearGradientBrush CreateSpecularSheenBrush(bool isDark)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            [
                new GradientStop(Colors.Transparent, 0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString(isDark ? "#38FFFFFF" : "#AAFFFFFF"), 0.5),
                new GradientStop(Colors.Transparent, 1.0)
            ]
        };
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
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
                new GradientStop((Color)ColorConverter.ConvertFromString(topLeftHex), 0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString(midHex), 0.5),
                new GradientStop((Color)ColorConverter.ConvertFromString(bottomRightHex), 1.0)
            ]
        };
        brush.Freeze();
        return brush;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_initialized)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        }
    }
}
