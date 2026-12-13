using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Platform.Win32.Dialogs;
using SnapFind.Platform.Win32.Explorer;
using SnapFind.Protocol;

namespace SnapFind.App.ViewModels;

public sealed record QuickSwitchFolderItem(
    string Name,
    string Path,
    string GroupLabel,
    string Badge,
    bool IsActiveTab);

public sealed class QuickSwitchViewModel : INotifyPropertyChanged
{
    private readonly Dispatcher _dispatcher;
    private readonly ExplorerWindowService _explorerService;
    private readonly DialogJumpService _jumpService;
    private readonly FrecencyStore _frecency;
    private readonly SnapFindIpcClient _ipcClient;

    private CancellationTokenSource? _searchCts;
    private IReadOnlyList<OpenExplorerFolder> _cachedOpenFolders = [];
    private nint _targetDialogHwnd;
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
        SnapFindIpcClient ipcClient)
    {
        _dispatcher = dispatcher;
        _explorerService = explorerService;
        _jumpService = jumpService;
        _frecency = frecency;
        _ipcClient = ipcClient;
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

    public event PropertyChangedEventHandler? PropertyChanged;

    public void BeginAttachToDialog(FileDialogInfo info)
    {
        _targetDialogHwnd = info.Hwnd;
        _queryText = string.Empty;
        OnPropertyChanged(nameof(QueryText));
        IsElevatedWarning = info.IsElevated;
        ShowToast = false;

        // Render cached open Explorer tabs + hot folders on frame 0 without waiting for COM IShellWindows.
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
        List<QuickSwitchFolderItem> items = [];

        try
        {
            if (string.IsNullOrEmpty(q))
            {
                IReadOnlyList<OpenExplorerFolder> open = await _explorerService.GetOpenExplorerFoldersAsync(ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;

                _cachedOpenFolders = open;
                items = BuildDefaultFolderItems(open);
            }
            else
            {
                HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

                if (_ipcClient.ConnectionState == IpcConnectionState.Connected)
                {
                    using var ipcCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    ipcCts.CancelAfter(300);
                    try
                    {
                        SearchResponse res = await _ipcClient.SearchAsync(
                            new SearchRequest(q, MaxResults: 30, Filter: SearchFilter.Folder),
                            ipcCts.Token).ConfigureAwait(false);

                        foreach (SearchResultDto dto in res.Items)
                        {
                            string full = Path.Combine(dto.ParentPath, dto.Name);
                            if (seen.Add(full))
                            {
                                items.Add(new QuickSwitchFolderItem(dto.Name, full, "索引目录", "目录", false));
                            }
                        }
                    }
                    catch
                    {
                        // Fall back cleanly to local Frecency + open folders.
                    }
                }

                foreach (HotMatch hot in _frecency.QueryHot(q, 15))
                {
                    if (hot.Entry.IsDir && seen.Add(hot.Entry.ItemKey))
                    {
                        items.Add(new QuickSwitchFolderItem(hot.Entry.Title, hot.Entry.ItemKey, "常用目录", "热表", false));
                    }
                }
            }

            if (ct.IsCancellationRequested) return;

            _ = _dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                ApplyFoldersIfChanged(items);
            });
        }
        catch (OperationCanceledException)
        {
        }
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
                isPrimaryCurrentTab));
        }

        var seen = new HashSet<string>(open.Select(o => o.Path), StringComparer.OrdinalIgnoreCase);
        foreach (HotMatch hot in _frecency.QueryHot(string.Empty, 20))
        {
            if (hot.Entry.IsDir &&
                FrecencyStore.IsLocalFileSystemPath(hot.Entry.ItemKey) &&
                seen.Add(hot.Entry.ItemKey))
            {
                items.Add(new QuickSwitchFolderItem(
                    hot.Entry.Title,
                    hot.Entry.ItemKey,
                    "最近 / 常用",
                    string.Empty,
                    false));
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
                if (Folders[i] != nextItems[i])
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
        }

        SelectedItem = Folders.Count > 0 ? Folders[0] : null;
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
        await JumpToPathAsync(_targetDialogHwnd, item.Path, item.Name).ConfigureAwait(true);
    }

    public async Task JumpToMostRecentExplorerAsync(nint dialogHwnd)
    {
        IReadOnlyList<OpenExplorerFolder> open = await _explorerService.GetOpenExplorerFoldersAsync().ConfigureAwait(true);
        if (open.Count == 0)
        {
            ShowTempToast("未检测到已打开的资源管理器窗口");
            return;
        }

        await JumpToPathAsync(dialogHwnd, open[0].Path, open[0].Name).ConfigureAwait(true);
    }

    public async Task JumpToPathAsync(nint dialogHwnd, string path, string? displayName = null)
    {
        DialogJumpResult result = await _jumpService.JumpToDirectoryAsync(dialogHwnd, path).ConfigureAwait(true);
        if (result.Status is DialogJumpStatus.UipiFallbackCopyPath or DialogJumpStatus.TimeoutFallbackCopyPath)
        {
            Clipboard.SetText(result.TargetDirectory);
            ShowTempToast(result.Message);
            return;
        }

        string title = displayName ?? Path.GetFileName(result.TargetDirectory);
        if (string.IsNullOrEmpty(title)) title = result.TargetDirectory;
        string parent = Path.GetDirectoryName(result.TargetDirectory) ?? result.TargetDirectory;
        _ = _frecency.RecordLaunchAsync(result.TargetDirectory, title, parent, isDir: true, kind: "folder");

        ShowTempToast(string.IsNullOrEmpty(result.PreservedFilename)
            ? $"已跳转至 {title}"
            : $"已跳转 · 保留 {result.PreservedFilename}");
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
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
