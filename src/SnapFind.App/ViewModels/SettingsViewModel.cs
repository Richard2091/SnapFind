using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using SnapFind.App.Services;
using SnapFind.Core.Ipc;
using SnapFind.Core.Plugins;
using SnapFind.Core.Settings;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;

namespace SnapFind.App.ViewModels;

public sealed record ThemeChoiceItem(
    string Id,
    string DisplayName,
    string Description,
    string PreviewBgHex,
    string PreviewCardHex,
    string PreviewAccentHex,
    string PreviewTextHex,
    bool IsSelected);

public sealed record ColorModeChoiceItem(ThemeColorMode Mode, string Label, bool IsSelected);
public sealed record FavoriteFolderItem(string Name, string FullPath);

public sealed class CommonToolSetting(CommonToolDefinition definition, SettingsViewModel owner) : INotifyPropertyChanged
{
    public CommonToolDefinition Definition { get; } = definition;
    public System.Windows.Media.ImageSource Icon => CommonToolIcons.Get(Definition.Id);
    public string Aliases { get; } = string.Join("、", definition.Aliases);
    public string? Source => Definition.PluginName is null ? null : $"来自插件「{Definition.PluginName}」";

    public bool Enabled
    {
        get => owner.IsCommonToolEnabled(Definition.Id);
        set => owner.SetCommonToolEnabled(Definition.Id, value);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Enabled)));
}

public sealed partial class SettingsViewModel : INotifyPropertyChanged
{
    private readonly Func<AppSettings> _getSettings;
    private readonly Action<AppSettings> _updateSettings;
    private readonly ThemeManager _themeManager;
    private readonly SnapFindIpcClient _ipcClient;
    private readonly Action _triggerReindex;
    private readonly Func<bool>? _isElevatedTaskInstalled;
    private readonly Action<Action<string>>? _installElevatedTask;
    private readonly Action<Action<string>>? _uninstallElevatedTask;
    private readonly Func<Task<string>>? _buildDiagnostics;
    private readonly string? _themesDirectory;
    private readonly Func<IReadOnlyList<CommonToolDefinition>>? _getCommonTools;

    private int _selectedNavIndex;
    private string _newFavoritePath = string.Empty;
    private string _feedbackMessage = string.Empty;
    private System.Windows.Threading.DispatcherTimer? _feedbackTimer;

    public SettingsViewModel(
        Func<AppSettings> getSettings,
        Action<AppSettings> updateSettings,
        ThemeManager themeManager,
        SnapFindIpcClient ipcClient,
        Action triggerReindex,
        Func<bool>? isElevatedTaskInstalled = null,
        Action<Action<string>>? installElevatedTask = null,
        Action<Action<string>>? uninstallElevatedTask = null,
        Func<Task<string>>? buildDiagnostics = null,
        string? themesDirectory = null,
        Func<IReadOnlyList<CommonToolDefinition>>? getCommonTools = null)
    {
        _getSettings = getSettings;
        _updateSettings = updateSettings;
        _themeManager = themeManager;
        _ipcClient = ipcClient;
        _triggerReindex = triggerReindex;
        _isElevatedTaskInstalled = isElevatedTaskInstalled;
        _installElevatedTask = installElevatedTask;
        _uninstallElevatedTask = uninstallElevatedTask;
        _buildDiagnostics = buildDiagnostics;
        _themesDirectory = themesDirectory;
        _getCommonTools = getCommonTools;

        RefreshAll();
    }

    public ObservableCollection<ThemeChoiceItem> Themes { get; } = [];
    public ObservableCollection<ColorModeChoiceItem> ColorModes { get; } = [];
    public ObservableCollection<string> FavoriteFolders { get; } = [];
    public ObservableCollection<FavoriteFolderItem> FavoriteFolderItems { get; } = [];
    public ObservableCollection<CommonToolSetting> CommonTools { get; } = [];

    public string AppVersion { get; } = $"版本 {typeof(SettingsViewModel).Assembly.GetName().Version?.ToString(3)}";

    public int SelectedNavIndex
    {
        get => _selectedNavIndex;
        set
        {
            if (_selectedNavIndex != value)
            {
                _selectedNavIndex = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsGeneralPage));
                OnPropertyChanged(nameof(IsSearchPage));
                OnPropertyChanged(nameof(IsAppearancePage));
                OnPropertyChanged(nameof(IsFavoritesPage));
                OnPropertyChanged(nameof(IsIntegrationPage));
                OnPropertyChanged(nameof(IsServicePage));
                OnPropertyChanged(nameof(IsSortingPage));
                OnPropertyChanged(nameof(IsQuickSwitchPage));
            }
        }
    }

    public bool IsGeneralPage => _selectedNavIndex == 0;
    public bool IsSearchPage => _selectedNavIndex == 1;
    public bool IsAppearancePage => _selectedNavIndex == 2;
    public bool IsFavoritesPage => _selectedNavIndex == 3;
    public bool IsIntegrationPage => _selectedNavIndex == 4;
    public bool IsServicePage => _selectedNavIndex == 5;
    public bool IsSortingPage => _selectedNavIndex == 6;
    public bool IsQuickSwitchPage => _selectedNavIndex == 7;

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Bound via WPF instance DataContext.")]
    public int MaxLauncherRecentCount => AppSettings.MaxLauncherRecentCount;

    public int MinLauncherResultLimit { get; } = AppSettings.MinLauncherResultLimit;
    public int MaxLauncherResultLimit { get; } = AppSettings.MaxLauncherResultLimit;

    public bool HasFavoriteFolders => FavoriteFolderItems.Count > 0;
    public bool IsFavoritesEmpty => FavoriteFolderItems.Count == 0;

    public string SelectedHotKeyPreset => _getSettings().HotKeyPreset;

    public void CommitHotKey(string value)
    {
        if (value != SelectedHotKeyPreset)
        {
            _updateSettings(_getSettings() with { HotKeyPreset = value });
            OnPropertyChanged(nameof(SelectedHotKeyPreset));
            if (value == SelectedHotKeyPreset) FeedbackMessage = $"呼出快捷键已更新为 {value}";
        }
    }

    public bool EnableDoubleCtrlHotKey
    {
        get => _getSettings().EnableDoubleCtrlHotKey;
        set
        {
            if (value != _getSettings().EnableDoubleCtrlHotKey)
            {
                _updateSettings(_getSettings() with { EnableDoubleCtrlHotKey = value });
                OnPropertyChanged();
            }
        }
    }

    public bool EnableQuickSwitch
    {
        get => _getSettings().EnableQuickSwitch;
        set => UpdateToggle(_getSettings() with { EnableQuickSwitch = value });
    }

    public bool ShowQuickSwitchType
    {
        get => _getSettings().ShowQuickSwitchType;
        set => UpdateToggle(_getSettings() with { ShowQuickSwitchType = value });
    }

    public bool ShowResultType
    {
        get => _getSettings().ShowResultType;
        set => UpdateToggle(_getSettings() with { ShowResultType = value });
    }

    public bool EnableFolderFilter
    {
        get => _getSettings().EnableFolderFilter;
        set => UpdateToggle(_getSettings() with { EnableFolderFilter = value });
    }

    public bool EnableFileFilter
    {
        get => _getSettings().EnableFileFilter;
        set => UpdateToggle(_getSettings() with { EnableFileFilter = value });
    }

    public bool EnableCalculator
    {
        get => _getSettings().EnableCalculator;
        set => UpdateToggle(_getSettings() with { EnableCalculator = value });
    }

    public bool EnableCommands
    {
        get => _getSettings().EnableCommands;
        set => UpdateToggle(_getSettings() with { EnableCommands = value });
    }

    public bool EnableCommonTools
    {
        get => _getSettings().EnableCommonTools;
        set => UpdateToggle(_getSettings() with { EnableCommonTools = value });
    }

    private void UpdateToggle(AppSettings updated, [CallerMemberName] string? propertyName = null)
    {
        if (updated == _getSettings()) return;
        _updateSettings(updated);
        OnPropertyChanged(propertyName);
    }

    public bool EnableExplorerDirectTyping
    {
        get => _getSettings().EnableExplorerDirectTyping;
        set
        {
            if (value != _getSettings().EnableExplorerDirectTyping)
            {
                _updateSettings(_getSettings() with { EnableExplorerDirectTyping = value });
                OnPropertyChanged();
            }
        }
    }

    public bool EnableBlankSpaceDoubleClick
    {
        get => _getSettings().EnableBlankSpaceDoubleClick;
        set
        {
            if (value != _getSettings().EnableBlankSpaceDoubleClick)
            {
                _updateSettings(_getSettings() with { EnableBlankSpaceDoubleClick = value });
                OnPropertyChanged();
            }
        }
    }

    public bool LaunchAtStartup
    {
        get => _getSettings().LaunchAtStartup;
        set
        {
            if (value != _getSettings().LaunchAtStartup)
            {
                _updateSettings(_getSettings() with { LaunchAtStartup = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>
    /// Recent items listed by the empty launcher. Nullable double to bind straight to WPF-UI's NumberBox;
    /// a cleared box counts as 0 and out-of-range or fractional input snaps back to a valid whole number.
    /// </summary>
    public double? LauncherRecentCount
    {
        get => _getSettings().LauncherRecentCount;
        set
        {
            int count = value is { } v && double.IsFinite(v)
                ? (int)Math.Clamp(Math.Round(v), 0, AppSettings.MaxLauncherRecentCount)
                : 0;

            if (count != _getSettings().LauncherRecentCount)
            {
                _updateSettings(_getSettings() with { LauncherRecentCount = count });
                FeedbackMessage = count == 0 ? "快捷搜索已关闭最近使用列表" : $"快捷搜索将显示最近使用的 {count} 项";
            }

            // Always re-raise so the box shows the normalized value (e.g. blank → 0, 99 → 50).
            OnPropertyChanged();
        }
    }

    public double? LauncherResultLimit
    {
        get => _getSettings().LauncherResultLimit;
        set
        {
            int limit = value is { } v && double.IsFinite(v)
                ? (int)Math.Clamp(Math.Round(v), MinLauncherResultLimit, MaxLauncherResultLimit)
                : MaxLauncherResultLimit;
            AppSettings current = _getSettings();
            if (limit != current.LauncherResultLimit)
            {
                _updateSettings(current with { LauncherResultLimit = limit });
            }
            OnPropertyChanged();
        }
    }

    internal bool IsCommonToolEnabled(string id)
        => !_getSettings().DisabledCommonTools.Contains(id, StringComparer.OrdinalIgnoreCase);

    internal void SetCommonToolEnabled(string id, bool enabled)
    {
        if (enabled == IsCommonToolEnabled(id)) return;
        AppSettings settings = _getSettings();
        _updateSettings(settings with
        {
            DisabledCommonTools = enabled
                ? settings.DisabledCommonTools.Where(key => !string.Equals(key, id, StringComparison.OrdinalIgnoreCase)).ToArray()
                : [.. settings.DisabledCommonTools, id]
        });
    }

    private void RefreshCommonTools()
    {
        IReadOnlyList<CommonToolDefinition> definitions = _getCommonTools?.Invoke() ?? CommonToolRegistry.BuiltIns;
        // Preserve existing controls, keyboard focus and scroll position when only preferences changed.
        if (!CommonTools.Select(tool => tool.Definition).SequenceEqual(definitions))
        {
            CommonTools.Clear();
            foreach (CommonToolDefinition tool in definitions) CommonTools.Add(new CommonToolSetting(tool, this));
            return;
        }
        foreach (CommonToolSetting tool in CommonTools) tool.Refresh();
    }

    public bool EnableAnimations
    {
        get => _getSettings().EnableAnimations;
        set
        {
            if (value != _getSettings().EnableAnimations)
            {
                _updateSettings(_getSettings() with { EnableAnimations = value });
                OnPropertyChanged();
            }
        }
    }

    public string NewFavoritePath
    {
        get => _newFavoritePath;
        set
        {
            if (_newFavoritePath != value)
            {
                _newFavoritePath = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsServiceConnected => _ipcClient.ConnectionState == IpcConnectionState.Connected;
    public bool IsElevatedTaskInstalled => _isElevatedTaskInstalled?.Invoke() ?? false;

    public string ServiceStatusSummary => IsServiceConnected
        ? "已连接文件索引，正在跟踪文件变化"
        : "等待文件索引连接，仍可使用最近记录和插件";

    public string ServiceRailStatus => IsServiceConnected ? "文件索引已就绪" : "索引服务未连接";

    public string ElevatedTaskStatusSummary
    {
        get
        {
            if (_isElevatedTaskInstalled is null) return "标准按需启动模式";
            return IsElevatedTaskInstalled
                ? "已安装索引计划任务，登录时自动启动索引"
                : "未安装索引计划任务";
        }
    }

    public bool CanManageElevatedTask => _installElevatedTask is not null;

    public string FeedbackMessage
    {
        get => _feedbackMessage;
        private set
        {
            if (_feedbackMessage != value)
            {
                _feedbackMessage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasFeedback));
            }

            // Toasts dismiss themselves; repeating the same message restarts the countdown.
            if (!string.IsNullOrEmpty(value))
            {
                RestartFeedbackTimer();
            }
        }
    }

    public bool HasFeedback => !string.IsNullOrEmpty(_feedbackMessage);

    private void RestartFeedbackTimer()
    {
        if (_feedbackTimer is null)
        {
            _feedbackTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromSeconds(3.2),
                System.Windows.Threading.DispatcherPriority.Background,
                (_, _) =>
                {
                    _feedbackTimer?.Stop();
                    FeedbackMessage = string.Empty;
                },
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
        }

        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshAll()
    {
        AppSettings s = _getSettings();

        Themes.Clear();
        bool dark = _themeManager.IsDarkMode;
        foreach (ThemeDefinition t in _themeManager.AvailableThemes)
        {
            ThemePaletteSpec spec = dark ? t.Dark : t.Light;
            string cardHex = dark ? "#22FFFFFF" : "#FFFFFFFF";
            Themes.Add(new ThemeChoiceItem(
                t.Id,
                t.DisplayName,
                t.IsUserDefined
                    ? t.Description ?? $"自定义主题 · themes\\{t.Id}\\theme.json"
                    : GetThemeDescription(t.Id),
                spec.WindowBg,
                cardHex,
                spec.Accent,
                spec.TextPrimary,
                string.Equals(t.Id, _themeManager.CurrentThemeId, StringComparison.OrdinalIgnoreCase)));
        }

        ColorModes.Clear();
        ColorModes.Add(new ColorModeChoiceItem(ThemeColorMode.System, "跟随系统", _themeManager.ColorMode == ThemeColorMode.System));
        ColorModes.Add(new ColorModeChoiceItem(ThemeColorMode.Light, "浅色模式", _themeManager.ColorMode == ThemeColorMode.Light));
        ColorModes.Add(new ColorModeChoiceItem(ThemeColorMode.Dark, "深色模式", _themeManager.ColorMode == ThemeColorMode.Dark));

        FavoriteFolders.Clear();
        FavoriteFolderItems.Clear();
        foreach (string fav in s.FavoriteFolders)
        {
            FavoriteFolders.Add(fav);
            string name = Path.GetFileName(fav.TrimEnd('\\'));
            if (string.IsNullOrEmpty(name)) name = fav;
            FavoriteFolderItems.Add(new FavoriteFolderItem(name, fav));
        }

        OnPropertyChanged(nameof(HasFavoriteFolders));
        OnPropertyChanged(nameof(IsFavoritesEmpty));
        OnPropertyChanged(nameof(SelectedHotKeyPreset));
        OnPropertyChanged(nameof(EnableDoubleCtrlHotKey));
        OnPropertyChanged(nameof(EnableQuickSwitch));
        OnPropertyChanged(nameof(ShowQuickSwitchType));
        OnPropertyChanged(nameof(ShowResultType));
        OnPropertyChanged(nameof(EnableFolderFilter));
        OnPropertyChanged(nameof(EnableFileFilter));
        OnPropertyChanged(nameof(EnableCalculator));
        OnPropertyChanged(nameof(EnableCommands));
        OnPropertyChanged(nameof(EnableCommonTools));
        OnPropertyChanged(nameof(EnableExplorerDirectTyping));
        OnPropertyChanged(nameof(EnableBlankSpaceDoubleClick));
        OnPropertyChanged(nameof(LaunchAtStartup));
        OnPropertyChanged(nameof(LauncherRecentCount));
        OnPropertyChanged(nameof(LauncherResultLimit));
        RefreshCommonTools();
        OnPropertyChanged(nameof(EnableAnimations));
        OnPropertyChanged(nameof(IsServiceConnected));
        OnPropertyChanged(nameof(IsElevatedTaskInstalled));
        OnPropertyChanged(nameof(ServiceStatusSummary));
        OnPropertyChanged(nameof(ServiceRailStatus));
        OnPropertyChanged(nameof(ElevatedTaskStatusSummary));

        RefreshSorting();
    }

    public void SelectTheme(string themeId)
    {
        AppSettings s = _getSettings() with { ThemeId = themeId };
        _updateSettings(s);
        RefreshAll();
    }

    public bool CanOpenThemesFolder => !string.IsNullOrEmpty(_themesDirectory);

    /// <summary>Surfaces a status message (e.g. a theme.json validation error) in the Settings Center feedback bar.</summary>
    public void ShowFeedback(string message) => FeedbackMessage = message;

    public void OpenThemesFolder()
    {
        if (string.IsNullOrEmpty(_themesDirectory)) return;
        try
        {
            Directory.CreateDirectory(_themesDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_themesDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            FeedbackMessage = $"无法打开主题文件夹：{ex.Message}";
        }
    }

    public void SelectColorMode(ThemeColorMode mode)
    {
        AppSettings s = _getSettings() with { ColorMode = mode };
        _updateSettings(s);
        RefreshAll();
    }

    public void AddFavoriteFolder(string? candidatePath = null)
    {
        string raw = (candidatePath ?? NewFavoritePath).Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(raw) || !Directory.Exists(raw))
        {
            FeedbackMessage = "请选择或输入有效的本地文件夹路径";
            return;
        }

        string full = Path.GetFullPath(raw);
        if (full.Length > 3) full = full.TrimEnd('\\');

        AppSettings s = _getSettings();
        if (s.FavoriteFolders.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase)))
        {
            FeedbackMessage = "该目录已在收藏夹中";
            return;
        }

        _updateSettings(s with { FavoriteFolders = [.. s.FavoriteFolders, full] });
        NewFavoritePath = string.Empty;
        RefreshAll();
        FeedbackMessage = $"已添加到收藏目录：{full}";
    }

    public void RemoveFavoriteFolder(string path)
    {
        AppSettings s = _getSettings();
        List<string> remaining = s.FavoriteFolders
            .Where(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _updateSettings(s with { FavoriteFolders = remaining });
        RefreshAll();
        FeedbackMessage = "已移出收藏目录";
    }

    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Called from WPF click handlers.")]
    public void OpenFavoriteFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell launch error.
        }
    }

    public void TriggerReindexNow()
    {
        _triggerReindex();
        FeedbackMessage = "已请求重建文件索引";
    }

    public void InstallElevatedTask()
    {
        _installElevatedTask?.Invoke(msg =>
        {
            FeedbackMessage = msg;
            RefreshAll();
        });
    }

    public void UninstallElevatedTask()
    {
        _uninstallElevatedTask?.Invoke(msg =>
        {
            FeedbackMessage = msg;
            RefreshAll();
        });
    }

    public async Task CopyDiagnosticsAsync()
    {
        if (_buildDiagnostics is null) return;
        try
        {
            string report = await _buildDiagnostics().ConfigureAwait(true);
            Clipboard.SetText(report);
            FeedbackMessage = "自诊断报告已复制到剪贴板";
        }
        catch (Exception ex)
        {
            FeedbackMessage = $"复制诊断报告失败：{ex.Message}";
        }
    }

    private static string GetThemeDescription(string id) => id switch
    {
        "obsidian-fluent" => "碳黑磨砂与冰蓝高亮，高对比均衡之选",
        "win11-mica" => "柔和云母质感搭配靛蓝主题点缀",
        "win10-classic" => "经典石墨质感，线条利落信息密度高",
        "liquid-glass" => "通透液态玻璃与顶部微高光折边",
        _ => "双色自适应主题"
    };

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
