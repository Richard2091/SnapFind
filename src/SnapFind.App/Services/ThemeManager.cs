using System.Windows;
using System.Windows.Interop;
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
/// <remarks>
/// Built-in and user themes (<c>themes/&lt;id&gt;/theme.json</c>) share one pipeline: the next brush dictionary is
/// built in isolation first and only then swapped into <c>Application.Resources.MergedDictionaries</c> in a single
/// replacement. If building fails, the live theme stays untouched and <see cref="ThemeApplyFailed"/> is raised.
/// </remarks>
public sealed class ThemeManager : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private ResourceDictionary? _activeThemeDictionary;
    private ThemeDefinition? _activeDefinition;
    private IReadOnlyList<ThemeDefinition> _userThemes = [];
    private string _requestedThemeId = BuiltInThemes.DefaultThemeId;
    private ThemeColorMode _requestedColorMode = ThemeColorMode.System;
    private string? _reportedMissingThemeId;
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

    /// <summary>ID of the theme that is actually live (the default theme while the requested one is unavailable).</summary>
    public string CurrentThemeId => _currentThemeId;

    /// <summary>ID stored in settings; may name a user theme that is currently missing or invalid.</summary>
    public string RequestedThemeId => _requestedThemeId;

    public ThemeColorMode ColorMode => _requestedColorMode;
    public bool IsDarkMode => _isDarkMode;
    public SnapFindBackdropKind BackdropKind => _backdropKind;

    /// <summary>The dictionary currently merged into the application resources.</summary>
    public ResourceDictionary? ActiveResources => _activeThemeDictionary;

    /// <summary>The definition that is actually live (null before <see cref="Initialize"/>).</summary>
    public ThemeDefinition? ActiveTheme => _activeDefinition;

    public IReadOnlyList<ThemeDefinition> UserThemes => _userThemes;

    /// <summary>Built-in themes followed by valid user themes, in picker order.</summary>
    public IReadOnlyList<ThemeDefinition> AvailableThemes => [.. BuiltInThemes.All, .. _userThemes];

    public event Action<bool, SnapFindBackdropKind>? ThemeChanged;

    /// <summary>
    /// Raised (on the dispatcher thread) with a Chinese message when a theme could not be applied or was rejected;
    /// the previously applied theme stays live.
    /// </summary>
    public event Action<string>? ThemeApplyFailed;

    public void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        ApplyTheme(forceNotify: true);
    }

    public void SetTheme(string themeId, ThemeColorMode colorMode)
    {
        _requestedThemeId = string.IsNullOrWhiteSpace(themeId) ? BuiltInThemes.DefaultThemeId : themeId.Trim();
        _requestedColorMode = colorMode;
        ApplyTheme(forceNotify: true);
    }

    /// <summary>
    /// Replaces the set of user themes (startup load or hot reload). Each new or changed theme must build both of
    /// its brush dictionaries; one that fails keeps its previous version. If the requested theme changed, became
    /// available, or was fixed, it is re-applied. Returns true when the live theme was re-applied.
    /// </summary>
    public bool SetUserThemes(IReadOnlyList<ThemeDefinition> themes)
    {
        ArgumentNullException.ThrowIfNull(themes);

        var accepted = new List<ThemeDefinition>(themes.Count);
        foreach (ThemeDefinition theme in themes)
        {
            ThemeDefinition? previous = FindById(_userThemes, theme.Id);
            if (previous is not null && previous.Equals(theme))
            {
                accepted.Add(previous);
                continue;
            }

            if (ThemeResourceBuilder.TryValidate(theme, out string? error))
            {
                accepted.Add(theme);
                continue;
            }

            ThemeApplyFailed?.Invoke(previous is not null
                ? $"主题“{theme.DisplayName}”的画刷无法创建，已保留该主题上一版有效配色：{error}"
                : $"主题“{theme.DisplayName}”的画刷无法创建，未加载：{error}");
            if (previous is not null)
            {
                accepted.Add(previous);
            }
        }

        _userThemes = accepted;
        if (_activeDefinition is null)
        {
            return false; // Not initialized yet: Initialize()/SetTheme() will pick the requested theme up.
        }

        ThemeDefinition? target = Resolve(_requestedThemeId);
        if (target is null || Equals(target, _activeDefinition))
        {
            return false;
        }

        return ApplyTheme(forceNotify: false);
    }

    public void HandleSystemThemeBroadcast()
    {
        if (_disposed || _requestedColorMode != ThemeColorMode.System)
        {
            return;
        }

        ApplyTheme(forceNotify: false);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || _requestedColorMode != ThemeColorMode.System)
        {
            return;
        }

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            _ = _dispatcher.InvokeAsync(() => ApplyTheme(forceNotify: false));
        }
    }

    /// <summary>Built-in → user theme → the live definition (a user theme whose folder just vanished keeps rendering).</summary>
    private ThemeDefinition? Resolve(string themeId)
    {
        if (BuiltInThemes.TryGetById(themeId) is { } builtIn)
        {
            return builtIn;
        }

        if (FindById(_userThemes, themeId) is { } user)
        {
            return user;
        }

        return _activeDefinition is not null && string.Equals(_activeDefinition.Id, themeId, StringComparison.OrdinalIgnoreCase)
            ? _activeDefinition
            : null;
    }

    private bool ApplyTheme(bool forceNotify)
    {
        ThemeDefinition? def = Resolve(_requestedThemeId);
        if (def is null)
        {
            def = BuiltInThemes.GetById(null);
            if (!string.Equals(_reportedMissingThemeId, _requestedThemeId, StringComparison.OrdinalIgnoreCase))
            {
                _reportedMissingThemeId = _requestedThemeId;
                ThemeApplyFailed?.Invoke($"找不到可用的主题“{_requestedThemeId}”（文件夹不存在或 theme.json 校验未通过），暂时使用默认主题 {def.DisplayName}");
            }
        }
        else
        {
            _reportedMissingThemeId = null;
        }

        if (TryApplyDefinition(def, _requestedColorMode, forceNotify, out bool applied))
        {
            return applied;
        }

        // Nothing has ever been applied (startup): never leave the windows without brushes.
        if (_activeThemeDictionary is null)
        {
            ThemeDefinition fallback = BuiltInThemes.GetById(null);
            if (!ReferenceEquals(def, fallback) && TryApplyDefinition(fallback, _requestedColorMode, forceNotify: true, out applied))
            {
                return applied;
            }
        }

        return false;
    }

    /// <returns>False only when the brush dictionary could not be built (live theme untouched).</returns>
    private bool TryApplyDefinition(ThemeDefinition def, ThemeColorMode colorMode, bool forceNotify, out bool applied)
    {
        applied = false;
        bool systemIsDark = SystemThemeDetector.IsSystemDarkMode();
        (ThemePaletteSpec palette, bool resolvedIsDark) = def.Resolve(colorMode, systemIsDark);
        SnapFindBackdropKind backdrop = palette.Backdrop == ThemeBackdropStyle.Mica
            ? SnapFindBackdropKind.Mica
            : SnapFindBackdropKind.Acrylic;

        bool changed = forceNotify ||
                       !Equals(def, _activeDefinition) ||
                       _colorMode != colorMode ||
                       _isDarkMode != resolvedIsDark ||
                       _backdropKind != backdrop;

        if (!changed)
        {
            return true;
        }

        // Validate in isolation: every brush must be creatable before any live resource is touched.
        ResourceDictionary nextDict;
        try
        {
            nextDict = ThemeResourceBuilder.Build(palette, resolvedIsDark);
        }
        catch (Exception ex)
        {
            ThemeApplyFailed?.Invoke($"主题“{def.DisplayName}”的画刷无法创建，已保留当前主题：{ex.Message}");
            return false;
        }

        _activeDefinition = def;
        _currentThemeId = def.Id;
        _colorMode = colorMode;
        _isDarkMode = resolvedIsDark;
        _backdropKind = backdrop;

        if (Application.Current is { } app)
        {
            ApplicationThemeManager.Apply(
                resolvedIsDark ? ApplicationTheme.Dark : ApplicationTheme.Light,
                WindowBackdropType.None,
                updateAccent: false);

            // Wpf.Ui resets both the window brush and the native clear color on a theme change.
            // Keep the margins of layered windows transparent, including hidden tray windows.
            foreach (Window window in app.Windows)
            {
                if (!window.AllowsTransparency) continue;

                window.Background = Brushes.Transparent;
                if (PresentationSource.FromVisual(window)?.CompositionTarget is HwndTarget target)
                {
                    target.BackgroundColor = Colors.Transparent;
                }
            }

            // One indexed replacement = one resource invalidation pass (no frame without theme brushes).
            var merged = app.Resources.MergedDictionaries;
            int index = _activeThemeDictionary is null ? -1 : merged.IndexOf(_activeThemeDictionary);
            if (index >= 0)
            {
                merged[index] = nextDict;
            }
            else
            {
                merged.Add(nextDict);
            }
        }

        _activeThemeDictionary = nextDict;
        applied = true;
        ThemeChanged?.Invoke(_isDarkMode, _backdropKind);
        return true;
    }

    private static ThemeDefinition? FindById(IReadOnlyList<ThemeDefinition> themes, string id)
    {
        foreach (ThemeDefinition theme in themes)
        {
            if (string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return theme;
            }
        }

        return null;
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
