using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;
using SnapFind.App.Services;
using SnapFind.Core.Ipc;
using SnapFind.Core.Settings;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;

namespace SnapFind.App.ViewModels;

public sealed record ThemeChoiceItem(string Id, string DisplayName, bool IsSelected);
public sealed record ColorModeChoiceItem(ThemeColorMode Mode, string Label, bool IsSelected);

public sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly Func<AppSettings> _getSettings;
    private readonly Action<AppSettings> _updateSettings;
    private readonly ThemeManager _themeManager;
    private readonly SnapFindIpcClient _ipcClient;
    private readonly Action _triggerReindex;
    private readonly Action<Action<string>>? _installElevatedTask;
    private readonly Action<Action<string>>? _uninstallElevatedTask;
    private readonly Func<bool>? _isElevatedTaskInstalled;

    private string _newFavoritePath = string.Empty;
    private string _feedbackMessage = string.Empty;

    public SettingsViewModel(
        Func<AppSettings> getSettings,
        Action<AppSettings> updateSettings,
        ThemeManager themeManager,
        SnapFindIpcClient ipcClient,
        Action triggerReindex,
        Func<bool>? isElevatedTaskInstalled = null,
        Action<Action<string>>? installElevatedTask = null,
        Action<Action<string>>? uninstallElevatedTask = null)
    {
        _getSettings = getSettings;
        _updateSettings = updateSettings;
        _themeManager = themeManager;
        _ipcClient = ipcClient;
        _triggerReindex = triggerReindex;
        _isElevatedTaskInstalled = isElevatedTaskInstalled;
        _installElevatedTask = installElevatedTask;
        _uninstallElevatedTask = uninstallElevatedTask;

        RefreshAll();
    }

    public ObservableCollection<ThemeChoiceItem> Themes { get; } = [];
    public ObservableCollection<ColorModeChoiceItem> ColorModes { get; } = [];
    public ObservableCollection<string> FavoriteFolders { get; } = [];
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "Bound via WPF instance DataContext.")]
    public IReadOnlyList<string> HotKeyPresets => GlobalHotKeyHost.AvailablePresets;

    public string SelectedHotKeyPreset
    {
        get => _getSettings().HotKeyPreset;
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && value != _getSettings().HotKeyPreset)
            {
                _updateSettings(_getSettings() with { HotKeyPreset = value });
                OnPropertyChanged();
                FeedbackMessage = $"全局热键已更新为 {value}";
            }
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
        set
        {
            if (value != _getSettings().EnableQuickSwitch)
            {
                _updateSettings(_getSettings() with { EnableQuickSwitch = value });
                OnPropertyChanged();
            }
        }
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

    public string ServiceStatusSummary => _ipcClient.ConnectionState == IpcConnectionState.Connected
        ? "后台 NTFS 索引已连接 · 实时增量监听中"
        : "等待后台索引连接 · 当前仅启用本地热表与插件";

    public string ElevatedTaskStatusSummary
    {
        get
        {
            if (_isElevatedTaskInstalled is null) return "标准按需启动模式";
            return _isElevatedTaskInstalled()
                ? "免重复 UAC 常驻索引任务已启用 (登录自动就绪)"
                : "尚未安装免重复 UAC 任务 (每次重启需 UAC 授权)";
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
        }
    }

    public bool HasFeedback => !string.IsNullOrEmpty(_feedbackMessage);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshAll()
    {
        AppSettings s = _getSettings();

        Themes.Clear();
        foreach (ThemeDefinition t in BuiltInThemes.All)
        {
            Themes.Add(new ThemeChoiceItem(t.Id, t.DisplayName, string.Equals(t.Id, _themeManager.CurrentThemeId, StringComparison.OrdinalIgnoreCase)));
        }

        ColorModes.Clear();
        ColorModes.Add(new ColorModeChoiceItem(ThemeColorMode.System, "跟随系统", _themeManager.ColorMode == ThemeColorMode.System));
        ColorModes.Add(new ColorModeChoiceItem(ThemeColorMode.Light, "浅色", _themeManager.ColorMode == ThemeColorMode.Light));
        ColorModes.Add(new ColorModeChoiceItem(ThemeColorMode.Dark, "深色", _themeManager.ColorMode == ThemeColorMode.Dark));

        FavoriteFolders.Clear();
        foreach (string fav in s.FavoriteFolders)
        {
            FavoriteFolders.Add(fav);
        }

        OnPropertyChanged(nameof(SelectedHotKeyPreset));
        OnPropertyChanged(nameof(EnableDoubleCtrlHotKey));
        OnPropertyChanged(nameof(EnableQuickSwitch));
        OnPropertyChanged(nameof(EnableExplorerDirectTyping));
        OnPropertyChanged(nameof(EnableBlankSpaceDoubleClick));
        OnPropertyChanged(nameof(LaunchAtStartup));
        OnPropertyChanged(nameof(ServiceStatusSummary));
        OnPropertyChanged(nameof(ElevatedTaskStatusSummary));
    }

    public void SelectTheme(string themeId)
    {
        AppSettings s = _getSettings() with { ThemeId = themeId };
        _updateSettings(s);
        RefreshAll();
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
            FeedbackMessage = "请输入有效的本地文件夹路径";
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
        FeedbackMessage = $"已收藏 {full}";
    }

    public void RemoveFavoriteFolder(string path)
    {
        AppSettings s = _getSettings();
        List<string> remaining = s.FavoriteFolders
            .Where(f => !string.Equals(f, path, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _updateSettings(s with { FavoriteFolders = remaining });
        RefreshAll();
    }

    public void TriggerReindexNow()
    {
        _triggerReindex();
        FeedbackMessage = "已触发后台 NTFS 全量索引刷新";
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

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
