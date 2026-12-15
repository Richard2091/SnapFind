using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Themes;

namespace SnapFind.Core.Settings;

/// <summary>
/// User preferences persisted to settings.json with Listary-inspired defaults.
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
    public SortingSettings Sorting { get; init; } = new();
}
