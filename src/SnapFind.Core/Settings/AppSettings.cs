using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Themes;

namespace SnapFind.Core.Settings;

/// <summary>
/// User preferences persisted to <c>settings.jsonc</c> (see <see cref="AppSettingsStore"/> for the on-disk layout)
/// with Listary-inspired defaults.
/// </summary>
public sealed record AppSettings
{
    public string ThemeId { get; init; } = BuiltInThemes.DefaultThemeId;
    public ThemeColorMode ColorMode { get; init; } = ThemeColorMode.System;
    public string HotKeyPreset { get; init; } = "Alt+Space";
    public bool EnableDoubleCtrlHotKey { get; init; } = true;
    public bool EnableQuickSwitch { get; init; } = true;
    public bool EnableExplorerDirectTyping { get; init; } = true;
    public bool EnableBlankSpaceDoubleClick { get; init; } = true;
    public bool LaunchAtStartup { get; init; }
    public IReadOnlyList<string> FavoriteFolders { get; init; } = [];

    /// <summary>Result ordering: type priority + global multi-key rules.</summary>
    public SortingSettings Sorting { get; init; } = new();

    /// <summary>Third-party plugin IDs that must not be loaded.</summary>
    public IReadOnlyList<string> DisabledPlugins { get; init; } = [];

    /// <summary>Plugin ID → replacement trigger keyword.</summary>
    public IReadOnlyDictionary<string, string> PluginTriggerOverrides { get; init; } = new Dictionary<string, string>();
}
