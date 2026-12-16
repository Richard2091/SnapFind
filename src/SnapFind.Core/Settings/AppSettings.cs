using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Themes;

namespace SnapFind.Core.Settings;

/// <summary>
/// User preferences persisted to <c>settings.jsonc</c> (see <see cref="AppSettingsStore"/> for the on-disk layout)
/// with Listary-inspired defaults.
/// </summary>
public sealed record AppSettings
{
    /// <summary>Upper bound for <see cref="LauncherRecentCount"/> (the launcher never lists more rows than this).</summary>
    public const int MaxLauncherRecentCount = 50;
    public const int MinLauncherResultLimit = 1;
    public const int MaxLauncherResultLimit = Search.SearchOrchestrator.MaxDisplayResults;

    public string ThemeId { get; init; } = BuiltInThemes.DefaultThemeId;
    public ThemeColorMode ColorMode { get; init; } = ThemeColorMode.System;
    public string HotKeyPreset { get; init; } = "Alt+Space";
    public bool EnableDoubleCtrlHotKey { get; init; } = true;
    public bool EnableQuickSwitch { get; init; } = true;
    public bool ShowQuickSwitchType { get; init; } = true;
    public bool EnableExplorerDirectTyping { get; init; } = true;
    public bool EnableBlankSpaceDoubleClick { get; init; } = true;
    public bool LaunchAtStartup { get; init; }
    public bool EnableAnimations { get; init; } = true;
    public bool ShowResultType { get; init; } = true;
    public bool EnableFolderFilter { get; init; } = true;
    public bool EnableFileFilter { get; init; } = true;
    public bool EnableCalculator { get; init; } = true;
    public bool EnableCommands { get; init; } = true;
    public bool EnableCommonTools { get; init; } = true;
    public IReadOnlyList<string> DisabledCommonTools { get; init; } = [];
    public IReadOnlyList<string> FavoriteFolders { get; init; } = [];

    /// <summary>
    /// How many recently used items the launcher lists while the query is empty (0 = list nothing,
    /// clamped to <see cref="MaxLauncherRecentCount"/>).
    /// </summary>
    public int LauncherRecentCount { get; init; }
    public int LauncherResultLimit { get; init; } = MaxLauncherResultLimit;
    /// <summary>Result ordering: type priority + global multi-key rules.</summary>
    public SortingSettings Sorting { get; init; } = new();

    /// <summary>Third-party plugin IDs that must not be loaded.</summary>
    public IReadOnlyList<string> DisabledPlugins { get; init; } = [];

    /// <summary>Plugin ID → replacement trigger keyword.</summary>
    public IReadOnlyDictionary<string, string> PluginTriggerOverrides { get; init; } = new Dictionary<string, string>();
}
