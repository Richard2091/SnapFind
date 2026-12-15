using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFind.App.Services;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Search;
using SnapFind.Platform.Win32.Dialogs;
using SnapFind.Platform.Win32.Explorer;
using SnapFind.Protocol;

namespace SnapFind.App.ViewModels;

public sealed class QuickSwitchFolderItem : INotifyPropertyChanged
{
    private ImageSource? _iconSource;

    public QuickSwitchFolderItem(
        string name,
        string path,
        string groupLabel,
        string badge,
        bool isActiveTab,
        bool isDir = true,
        int[][]? matchRanges = null)
    {
        Name = name;
        Path = path;
        GroupLabel = groupLabel;
        Badge = badge;
        IsActiveTab = isActiveTab;
        IsDir = isDir;
        MatchRanges = matchRanges;
    }

    public string Name { get; }
    public string Path { get; }
    public string GroupLabel { get; }
    public string Badge { get; }
    public bool IsActiveTab { get; }
    public bool IsDir { get; }
    public int[][]? MatchRanges { get; }

    public ImageSource? IconSource
    {
        get => _iconSource;
        set
        {
            if (!ReferenceEquals(_iconSource, value))
            {
                _iconSource = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IconSource)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRealIcon)));
            }
        }
    }

    public bool HasRealIcon => _iconSource is not null;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool ContentEquals(QuickSwitchFolderItem? other)
        => other is not null &&
           string.Equals(Name, other.Name, StringComparison.Ordinal) &&
           string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase) &&
           string.Equals(Badge, other.Badge, StringComparison.Ordinal) &&
           IsActiveTab == other.IsActiveTab &&
           IsDir == other.IsDir;
}

public sealed class QuickSwitchViewModel : INotifyPropertyChanged
{
    private readonly Dispatcher _dispatcher;
    private readonly ExplorerWindowService _explorerService;
    private readonly DialogJumpService _jumpService;
    private readonly FrecencyStore _frecency;
    private readonly SnapFindIpcClient _ipcClient;
    private readonly SearchOrchestrator _orchestrator;
    private readonly WpfIconCache _iconCache;
    private readonly Func<IReadOnlyList<string>> _getFavorites;

    private CancellationTokenSource? _searchCts;
    private IReadOnlyList<OpenExplorerFolder> _cachedOpenFolders = [];
    private nint _targetDialogHwnd;
    private FileDialogKind _dialogKind = FileDialogKind.OpenFile;
    private string _queryText = string.Empty;
    private QuickSwitchFolderItem? _selectedItem;
    private string _toastText = string.Empty;
    private bool _showToast;
    private bool _isElevatedWarning;

    public QuickSwitchViewModel(
        Dispatcher dispatcher,
        ExplorerWindowService explorerService,
        DialogJumpService jumpService,
        FrecencyStore frecency,
        SnapFindIpcClient ipcClient,
        SearchOrchestrator orchestrator,
        WpfIconCache iconCache,
        Func<IReadOnlyList<string>>? getFavorites = null)
    {
        _dispatcher = dispatcher;
        _explorerService = explorerService;
        _jumpService = jumpService;
        _frecency = frecency;
        _ipcClient = ipcClient;
        _orchestrator = orchestrator;
        _iconCache = iconCache;
        _getFavorites = getFavorites ?? (static () => []);
    }

    public ObservableCollection<QuickSwitchFolderItem> Folders { get; } = [];

    public string QueryText
    {
        get => _queryText;
        set
        {
            if (_queryText != value)
            {
                _queryText = value;
                OnPropertyChanged();
                _ = RefreshFoldersAsync();
            }
        }
    }

    public QuickSwitchFolderItem? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!ReferenceEquals(_selectedItem, value))
            {
                _selectedItem = value;
                OnPropertyChanged();
            }
        }
    }

    public string ToastText
    {
        get => _toastText;
        private set
        {
            if (_toastText != value)
            {
                _toastText = value;
                OnPropertyChanged();
            }
        }
    }

    public bool ShowToast
    {
        get => _showToast;
        private set
        {
            if (_showToast != value)
            {
                _showToast = value;
                OnPropertyChanged();
            }
        }
    }

    public bool IsElevatedWarning
    {
        get => _isElevatedWarning;
        private set
        {
            if (_isElevatedWarning != value)
            {
                _isElevatedWarning = value;
                OnPropertyChanged();
            }
        }
    }

    public string DialogModeBadge => _dialogKind switch
    {
        FileDialogKind.SaveFile => "另存为",
        FileDialogKind.PickFolder => "选文件夹",
        _ => "打开/上传"
    };

    public string SearchPlaceholder => _dialogKind switch
    {
        FileDialogKind.OpenFile => "搜索文件或目录 (拼音/关键词)...",
        FileDialogKind.PickFolder => "筛选目标文件夹...",
        _ => "筛选保存目录..."
    };

    public string FooterHint => _dialogKind switch
    {
        FileDialogKind.OpenFile => "点击目录跳转 · 点击文件定位并填入",
        FileDialogKind.PickFolder => "点击快速跳转目录",
        _ => "点击快速跳转 · 保留原文件名"
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    public void BeginAttachToDialog(FileDialogInfo info)
    {
        _targetDialogHwnd = info.Hwnd;
        _dialogKind = info.Kind;
        OnPropertyChanged(nameof(DialogModeBadge));
        OnPropertyChanged(nameof(SearchPlaceholder));
        OnPropertyChanged(nameof(FooterHint));

        _queryText = string.Empty;
        OnPropertyChanged(nameof(QueryText));
        IsElevatedWarning = info.IsElevated;
        ShowToast = false;

        List<QuickSwitchFolderItem> immediate = BuildDefaultFolderItems(_cachedOpenFolders);
        ApplyFoldersIfChanged(immediate);
    }

    public async Task AttachToDialogAsync(FileDialogInfo info)
    {
        BeginAttachToDialog(info);
        await RefreshFoldersAsync().ConfigureAwait(true);
    }

    public async Task RefreshFoldersAsync()
    {
        CancellationTokenSource? prev = Interlocked.Exchange(ref _searchCts, new CancellationTokenSource());
        prev?.Cancel();
        prev?.Dispose();
        CancellationToken ct = _searchCts!.Token;

        string q = _queryText.Trim();

        try
        {
            if (string.IsNullOrEmpty(q))
            {
                IReadOnlyList<OpenExplorerFolder> open = await _explorerService.GetOpenExplorerFoldersAsync(ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                _cachedOpenFolders = open;
                List<QuickSwitchFolderItem> items = BuildDefaultFolderItems(open);

                _ = _dispatcher.InvokeAsync(() =>
                {
                    if (ct.IsCancellationRequested) return;
                    ApplyFoldersIfChanged(items);
                });
                return;
            }

            SearchFilter filter = _dialogKind == FileDialogKind.OpenFile
                ? SearchFilter.All
                : SearchFilter.Folder;

            await _orchestrator.SearchFileSystemProgressiveAsync(
                q,
                filter,
                batch =>
                {
                    if (ct.IsCancellationRequested) return;
                    List<QuickSwitchFolderItem> mapped = MapSearchBatch(batch.Items);
                    _ = _dispatcher.InvokeAsync(() =>
                    {
                        if (ct.IsCancellationRequested) return;
                        ApplyFoldersIfChanged(mapped);
                    });
                },
                ct,
                maxResults: 40).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static List<QuickSwitchFolderItem> MapSearchBatch(IReadOnlyList<UnifiedSearchItem> items)
    {
        var mapped = new List<QuickSwitchFolderItem>(items.Count);
        foreach (UnifiedSearchItem item in items)
        {
            string badge = item.IsDir
                ? "文件夹"
                : Path.GetExtension(item.Title).TrimStart('.').ToUpperInvariant();
            if (string.IsNullOrEmpty(badge))
            {
                badge = "文件";
            }

            mapped.Add(new QuickSwitchFolderItem(
                item.Title,
                item.ItemKey,
                "索引搜索",
                badge,
                isActiveTab: false,
                isDir: item.IsDir,
                matchRanges: item.MatchRanges));
        }

        return mapped;
    }

    private List<QuickSwitchFolderItem> BuildDefaultFolderItems(IReadOnlyList<OpenExplorerFolder> open)
    {
        var items = new List<QuickSwitchFolderItem>(open.Count + 20);
        for (int i = 0; i < open.Count; i++)
        {
            OpenExplorerFolder f = open[i];
            bool isPrimaryCurrentTab = i == 0 && f.IsActiveTab;
            items.Add(new QuickSwitchFolderItem(
                f.Name,
                f.Path,
                "已打开的文件夹",
                isPrimaryCurrentTab ? "当前 Tab" : "打开",
                isPrimaryCurrentTab,
                isDir: true));
        }

        var seen = new HashSet<string>(open.Select(o => o.Path), StringComparer.OrdinalIgnoreCase);
        foreach (string favPath in _getFavorites())
        {
            if (string.IsNullOrWhiteSpace(favPath) || !seen.Add(favPath)) continue;
            string favName = Path.GetFileName(favPath.TrimEnd('\\'));
            if (string.IsNullOrEmpty(favName)) favName = favPath;
            items.Add(new QuickSwitchFolderItem(
                favName,
                favPath,
                "收藏夹",
                "收藏",
                isActiveTab: false,
                isDir: true));
        }

        foreach (HotMatch hot in _frecency.QueryHot(string.Empty, 20))
        {
            if (!FrecencyStore.IsLocalFileSystemPath(hot.Entry.ItemKey)) continue;
            if (!hot.Entry.IsDir && _dialogKind != FileDialogKind.OpenFile) continue;

            if (seen.Add(hot.Entry.ItemKey))
            {
                items.Add(new QuickSwitchFolderItem(
                    hot.Entry.Title,
                    hot.Entry.ItemKey,
                    "最近 / 常用",
                    hot.Entry.IsDir ? "常用" : "最近文件",
                    isActiveTab: false,
                    isDir: hot.Entry.IsDir));
            }
        }

        return items;
    }

    private void ApplyFoldersIfChanged(List<QuickSwitchFolderItem> nextItems)
    {
        if (Folders.Count == nextItems.Count)
        {
            bool identical = true;
            for (int i = 0; i < nextItems.Count; i++)
            {
                if (!Folders[i].ContentEquals(nextItems[i]))
                {
                    identical = false;
                    break;
                }
            }

            if (identical)
            {
                return;
            }
        }

        Folders.Clear();
        foreach (QuickSwitchFolderItem item in nextItems)
        {
            Folders.Add(item);
            ScheduleLazyIcon(item);
        }

        SelectedItem = Folders.Count > 0 ? Folders[0] : null;
    }

    private void ScheduleLazyIcon(QuickSwitchFolderItem item)
    {
        if (!FrecencyStore.IsLocalFileSystemPath(item.Path))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            ImageSource? icon = await _iconCache.GetIconAsync(item.Path, item.IsDir).ConfigureAwait(false);
            if (icon is not null)
            {
                _ = _dispatcher.InvokeAsync(() => item.IconSource = icon, DispatcherPriority.Background);
            }
        });
    }

    public async Task JumpSelectedAsync()
    {
        QuickSwitchFolderItem? target = SelectedItem ?? (Folders.Count > 0 ? Folders[0] : null);
        await JumpToItemAsync(target).ConfigureAwait(true);
    }

    public async Task JumpToItemAsync(QuickSwitchFolderItem? item)
    {
        if (item is null || _targetDialogHwnd == 0)
        {
            return;
        }

        SelectedItem = item;
        DialogJumpResult result = await _jumpService
            .JumpToTargetAsync(_targetDialogHwnd, item.Path, item.IsDir, _dialogKind)
            .ConfigureAwait(true);

        if (result.Status is DialogJumpStatus.UipiFallbackCopyPath or DialogJumpStatus.TimeoutFallbackCopyPath)
        {
            string copyText = !item.IsDir && _dialogKind == FileDialogKind.OpenFile
                ? item.Path
                : result.TargetDirectory;
            Clipboard.SetText(copyText);
            ShowTempToast(result.Message);
            return;
        }

        string parent = item.IsDir ? item.Path : (Path.GetDirectoryName(item.Path) ?? result.TargetDirectory);
        _ = _frecency.RecordLaunchAsync(item.Path, item.Name, parent, item.IsDir, item.IsDir ? "folder" : "file");
        ShowTempToast(result.Message);
    }

    public async Task JumpToMostRecentExplorerAsync(nint dialogHwnd)
    {
        IReadOnlyList<OpenExplorerFolder> open = await _explorerService.GetOpenExplorerFoldersAsync().ConfigureAwait(true);
        if (open.Count == 0)
        {
            ShowTempToast("未检测到已打开的资源管理器窗口");
            return;
        }

        DialogJumpResult result = await _jumpService
            .JumpToTargetAsync(dialogHwnd, open[0].Path, isDir: true, _dialogKind)
            .ConfigureAwait(true);

        if (result.Status is DialogJumpStatus.UipiFallbackCopyPath or DialogJumpStatus.TimeoutFallbackCopyPath)
        {
            Clipboard.SetText(result.TargetDirectory);
            ShowTempToast(result.Message);
            return;
        }

        ShowTempToast($"已跳转至 {open[0].Name}");
    }

    public void MoveSelection(int delta)
    {
        if (Folders.Count == 0) return;
        int idx = SelectedItem is null ? -1 : Folders.IndexOf(SelectedItem);
        int next = idx < 0 ? 0 : (idx + delta + Folders.Count) % Folders.Count;
        SelectedItem = Folders[next];
    }

    private void ShowTempToast(string message)
    {
        ToastText = message;
        ShowToast = true;

        // Let the toast retire on its own after it has been read.
        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.BeginInvoke(() =>
        {
            _toastTimer ??= CreateToastTimer(dispatcher);
            _toastTimer.Stop();
            _toastTimer.Start();
        });
    }

    private System.Windows.Threading.DispatcherTimer? _toastTimer;

    private System.Windows.Threading.DispatcherTimer CreateToastTimer(System.Windows.Threading.Dispatcher dispatcher)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromSeconds(3.2),
            System.Windows.Threading.DispatcherPriority.Background,
            (_, _) =>
            {
                _toastTimer?.Stop();
                ShowToast = false;
            },
            dispatcher);
        timer.Stop();
        return timer;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
