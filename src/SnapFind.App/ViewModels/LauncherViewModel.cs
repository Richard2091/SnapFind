using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFind.App.Services;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Metadata;
using SnapFind.Core.Plugins;
using SnapFind.Core.Search;
using SnapFind.Core.Service;
using SnapFind.Platform.Win32;
using SnapFind.Protocol;

namespace SnapFind.App.ViewModels;

public sealed class LauncherViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly SearchOrchestrator _orchestrator;
    private readonly FrecencyStore _frecency;
    private readonly LazyMetadataEnricher _metadataEnricher;
    private readonly WpfIconCache _iconCache;
    private readonly SnapFindIpcClient _ipcClient;
    private readonly string _pipeName;
    private readonly Func<IReadOnlyList<string>>? _getDegradationLogs;
    private readonly Func<IReadOnlyList<string>>? _getFavoriteFolders;
    private readonly Func<IReadOnlyList<string>>? _getPluginDiagnostics;

    private CancellationTokenSource? _searchCts;
    private string _queryText = string.Empty;
    private LauncherResultItemVm? _selectedItem;
    private LauncherActionItem? _selectedAction;
    private bool _isActionMenuOpen;
    private string _latencyText = string.Empty;
    private string _statusBannerText = string.Empty;
    private bool _showStatusBanner;
    private bool _showEmptyState;
    private DispatcherTimer? _emptyStateTimer;
    private bool _canRetryElevation;
    private string _hotKeyHint = "Alt+Space";
    private bool _uacDeclined;
    private bool _isIndexing;
    private double _lastPipeRttMs;

    public LauncherViewModel(
        Dispatcher dispatcher,
        SearchOrchestrator orchestrator,
        FrecencyStore frecency,
        LazyMetadataEnricher metadataEnricher,
        WpfIconCache iconCache,
        SnapFindIpcClient ipcClient,
        string pipeName,
        Func<IReadOnlyList<string>>? getDegradationLogs = null,
        Func<IReadOnlyList<string>>? getFavoriteFolders = null,
        Func<IReadOnlyList<string>>? getPluginDiagnostics = null)
    {
        _dispatcher = dispatcher;
        _orchestrator = orchestrator;
        _frecency = frecency;
        _metadataEnricher = metadataEnricher;
        _iconCache = iconCache;
        _ipcClient = ipcClient;
        _pipeName = pipeName;
        _getDegradationLogs = getDegradationLogs;
        _getFavoriteFolders = getFavoriteFolders;
        _getPluginDiagnostics = getPluginDiagnostics;

        _ipcClient.ConnectionStateChanged += OnIpcStateChanged;
        _ipcClient.IndexProgressReceived += OnIndexProgress;
        _ipcClient.IndexReadyReceived += OnIndexReady;
    }

    public ObservableCollection<LauncherResultItemVm> Results { get; } = [];
    public ObservableCollection<LauncherActionItem> ActiveActions { get; } = [];

    public string QueryText
    {
        get => _queryText;
        set
        {
            if (_queryText != value)
            {
                _queryText = value;
                CloseActionMenu();
                OnPropertyChanged();
                if (string.IsNullOrWhiteSpace(value))
                {
                    SetEmptyState(false);
                }

                TriggerSearch(value);
            }
        }
    }

    public LauncherResultItemVm? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!ReferenceEquals(_selectedItem, value))
            {
                _selectedItem = value;
                CloseActionMenu();
                OnPropertyChanged();
            }
        }
    }

    public bool IsActionMenuOpen
    {
        get => _isActionMenuOpen;
        private set
        {
            if (_isActionMenuOpen != value)
            {
                _isActionMenuOpen = value;
                OnPropertyChanged();
            }
        }
    }

    public LauncherActionItem? SelectedAction
    {
        get => _selectedAction;
        set
        {
            if (!ReferenceEquals(_selectedAction, value))
            {
                _selectedAction = value;
                OnPropertyChanged();
            }
        }
    }

    public string LatencyText
    {
        get => _latencyText;
        private set
        {
            if (_latencyText != value)
            {
                _latencyText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLatencyText));
            }
        }
    }

    public bool HasLatencyText => !string.IsNullOrEmpty(_latencyText);
    public bool HasResults => Results.Count > 0;

    /// <summary>
    /// "Nothing found" hint. Debounced so the empty first batch of a progressive search never
    /// flashes it before the real results arrive.
    /// </summary>
    public bool ShowEmptyState
    {
        get => _showEmptyState;
        private set
        {
            if (_showEmptyState != value)
            {
                _showEmptyState = value;
                OnPropertyChanged();
            }
        }
    }

    public string StatusBannerText
    {
        get => _statusBannerText;
        private set
        {
            if (_statusBannerText != value)
            {
                _statusBannerText = value;
                OnPropertyChanged();
            }
        }
    }

    public bool ShowStatusBanner
    {
        get => _showStatusBanner;
        private set
        {
            if (_showStatusBanner != value)
            {
                _showStatusBanner = value;
                OnPropertyChanged();
            }
        }
    }

    public bool CanRetryElevation
    {
        get => _canRetryElevation;
        private set
        {
            if (_canRetryElevation != value)
            {
                _canRetryElevation = value;
                OnPropertyChanged();
            }
        }
    }

    public string HotKeyHint
    {
        get => _hotKeyHint;
        set
        {
            if (_hotKeyHint != value)
            {
                _hotKeyHint = value;
                OnPropertyChanged();
            }
        }
    }

    public event Action? RequestHide;
    public event Action? RequestShutdown;
    public event Action? RequestOpenSettings;
    public event Action<string>? RequestToggleFavoriteFolder;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshInitialHotItems()
    {
        TriggerSearch(_queryText);
    }

    public void NotifyServiceLaunchResult(ServiceLaunchResult result)
    {
        _uacDeclined = result.Status == ServiceLaunchStatus.UacDeclined;
        UpdateBannerState();
    }

    public void RetryLaunchElevatedService()
    {
        ServiceLaunchResult result = StandaloneServiceLauncher.LaunchStandalone(_pipeName, requestElevation: true);
        NotifyServiceLaunchResult(result);
    }

    public void ShowTransientStatus(string message)
    {
        StatusBannerText = message;
        ShowStatusBanner = true;
    }

    public void MoveSelection(int delta)
    {
        if (Results.Count == 0) return;
        int idx = SelectedItem is null ? -1 : Results.IndexOf(SelectedItem);
        int next = idx < 0 ? 0 : (idx + delta + Results.Count) % Results.Count;
        SelectedItem = Results[next];
    }

    public void OpenActionMenu()
    {
        LauncherResultItemVm? item = SelectedItem ?? (Results.Count > 0 ? Results[0] : null);
        if (item is null) return;
        SelectedItem = item;

        bool isFavorite = item.IsDir && IsFavoriteFolder(item.ItemKey);
        IReadOnlyList<LauncherActionItem> actions = LauncherActionModel.BuildActionsForItem(
            item.ItemKey,
            item.IsDir,
            item.SourceKind,
            isFavorite);

        ActiveActions.Clear();
        foreach (LauncherActionItem action in actions)
        {
            ActiveActions.Add(action);
        }

        SelectedAction = ActiveActions.FirstOrDefault();
        IsActionMenuOpen = ActiveActions.Count > 0;
    }

    public void CloseActionMenu()
    {
        if (!IsActionMenuOpen) return;
        IsActionMenuOpen = false;
        ActiveActions.Clear();
        SelectedAction = null;
    }

    public void ToggleActionMenu()
    {
        if (IsActionMenuOpen)
        {
            CloseActionMenu();
        }
        else
        {
            OpenActionMenu();
        }
    }

    public void MoveActionSelection(int delta)
    {
        if (!IsActionMenuOpen || ActiveActions.Count == 0) return;
        int idx = SelectedAction is null ? -1 : ActiveActions.IndexOf(SelectedAction);
        int next = idx < 0 ? 0 : (idx + delta + ActiveActions.Count) % ActiveActions.Count;
        SelectedAction = ActiveActions[next];
    }

    public Task ExecuteSelectedActionAsync()
    {
        LauncherActionItem? action = SelectedAction ?? ActiveActions.FirstOrDefault();
        return action is null ? Task.CompletedTask : ExecuteActionAsync(action.ActionId);
    }

    public async Task ExecuteActionAsync(string actionId)
    {
        LauncherResultItemVm? item = SelectedItem ?? (Results.Count > 0 ? Results[0] : null);
        if (item is null) return;

        switch (actionId)
        {
            case "open":
                CloseActionMenu();
                await ExecuteSelectedAsync(revealInExplorer: false).ConfigureAwait(true);
                return;

            case "reveal":
                CloseActionMenu();
                await ExecuteSelectedAsync(revealInExplorer: true).ConfigureAwait(true);
                return;

            case "copy_path":
                Clipboard.SetText(item.ItemKey);
                CloseActionMenu();
                StatusBannerText = "已复制路径到剪贴板";
                ShowStatusBanner = true;
                return;

            case "open_terminal":
                if (FrecencyStore.IsLocalFileSystemPath(item.ItemKey) && ShellActionHelper.OpenTerminalInDirectory(item.ItemKey))
                {
                    CloseActionMenu();
                    RequestHide?.Invoke();
                }
                else
                {
                    StatusBannerText = "无法在目标路径打开终端";
                    ShowStatusBanner = true;
                }
                return;

            case "run_as_admin":
                if (FrecencyStore.IsLocalFileSystemPath(item.ItemKey) && !item.IsDir)
                {
                    CloseActionMenu();
                    if (ShellActionHelper.RunElevated(item.ItemKey))
                    {
                        _ = _frecency.RecordLaunchAsync(item.ItemKey, item.Title, item.Subtitle, item.IsDir, item.SourceKind);
                        RequestHide?.Invoke();
                    }
                }
                return;

            case "properties":
                if (FrecencyStore.IsLocalFileSystemPath(item.ItemKey))
                {
                    CloseActionMenu();
                    ShellActionHelper.ShowFileProperties(item.ItemKey);
                }
                return;

            case "toggle_favorite":
                if (item.IsDir && FrecencyStore.IsLocalFileSystemPath(item.ItemKey))
                {
                    RequestToggleFavoriteFolder?.Invoke(item.ItemKey);
                    bool nowFavorite = IsFavoriteFolder(item.ItemKey);
                    StatusBannerText = nowFavorite ? "已添加到收藏目录" : "已移出收藏目录";
                    ShowStatusBanner = true;
                    if (IsActionMenuOpen)
                    {
                        OpenActionMenu();
                    }
                }
                return;
        }
    }

    private bool IsFavoriteFolder(string path)
    {
        IReadOnlyList<string>? favorites = _getFavoriteFolders?.Invoke();
        if (favorites is null || favorites.Count == 0) return false;

        string normalized = path.TrimEnd('\\');
        return favorites.Any(f => string.Equals(f.TrimEnd('\\'), normalized, StringComparison.OrdinalIgnoreCase));
    }

    public async Task ExecuteSelectedAsync(bool revealInExplorer = false)
    {
        LauncherResultItemVm? item = SelectedItem ?? (Results.Count > 0 ? Results[0] : null);
        if (item is null) return;

        if (item.ItemKey == "sys:quit")
        {
            RequestShutdown?.Invoke();
            return;
        }

        if (item.ItemKey == "sys:settings")
        {
            RequestHide?.Invoke();
            RequestOpenSettings?.Invoke();
            return;
        }

        if (item.ItemKey == "sys:reindex")
        {
            if (_ipcClient.ConnectionState == IpcConnectionState.Connected)
            {
                try
                {
                    _ = await _ipcClient.ReindexAsync().ConfigureAwait(true);
                    StatusBannerText = "已触发后台 NTFS 索引重建";
                    ShowStatusBanner = true;
                }
                catch (Exception ex)
                {
                    StatusBannerText = ex.Message;
                    ShowStatusBanner = true;
                }
            }

            return;
        }

        if (item.ItemKey == "sys:diag")
        {
            string report = await BuildDiagnosticReportAsync().ConfigureAwait(true);
            Clipboard.SetText(report);
            StatusBannerText = "自诊断报告已复制到剪贴板";
            ShowStatusBanner = true;
            CanRetryElevation = false;
            return;
        }

        if (item.SourceKind == "calc")
        {
            Clipboard.SetText(item.Title);
            RequestHide?.Invoke();
            return;
        }

        // Third-party plugin results run their own action (script exec, DLL ExecuteAsync) and are never
        // recorded in Frecency: their keys are not launchable paths outside the owning plugin.
        if (item.Source is { DelegatesExecution: true, OwnerPlugin: { } owner, PluginPayload: { } payload })
        {
            if (owner is IPluginActionProbe probe && !probe.CanExecute(payload))
            {
                return; // Informational hint row: keep the launcher open.
            }

            try
            {
                await owner.ExecuteAsync(payload, null).ConfigureAwait(true);
                RequestHide?.Invoke();
            }
            catch (Exception ex)
            {
                StatusBannerText = $"插件 {owner.Metadata.Name} 执行失败：{ex.Message}";
                ShowStatusBanner = true;
            }

            return;
        }

        // File, folder, or application shortcut.
        string targetPath = item.ItemKey;
        try
        {
            if (revealInExplorer && FrecencyStore.IsLocalFileSystemPath(targetPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{targetPath}\"") { UseShellExecute = true });
            }
            else
            {
                Process.Start(new ProcessStartInfo(targetPath) { UseShellExecute = true });
            }

            _ = _frecency.RecordLaunchAsync(targetPath, item.Title, item.Subtitle, item.IsDir, item.SourceKind);
            RequestHide?.Invoke();
        }
        catch (Exception ex)
        {
            StatusBannerText = $"无法打开：{ex.Message}";
            ShowStatusBanner = true;
        }
    }

    private void TriggerSearch(string query)
    {
        CancellationTokenSource? prev = Interlocked.Exchange(ref _searchCts, new CancellationTokenSource());
        prev?.Cancel();
        prev?.Dispose();

        CancellationToken ct = _searchCts!.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await _orchestrator.SearchProgressiveAsync(
                    query,
                    batch => _ = _dispatcher.InvokeAsync(() => ApplyBatch(batch, ct)),
                    ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer keystroke.
            }
        }, ct);
    }

    private void ApplyBatch(SearchBatchResult batch, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;

        string? prevKey = SelectedItem?.ItemKey;
        Results.Clear();

        foreach (UnifiedSearchItem item in batch.Items)
        {
            var vm = new LauncherResultItemVm(item);
            Results.Add(vm);
            _ = EnrichItemAsync(vm, ct);
        }

        SelectedItem = Results.FirstOrDefault(r => string.Equals(r.ItemKey, prevKey, StringComparison.OrdinalIgnoreCase))
                       ?? (Results.Count > 0 ? Results[0] : null);

        LatencyText = string.IsNullOrWhiteSpace(QueryText)
            ? string.Empty
            : $"{batch.ElapsedMs:0.0} ms";

        OnPropertyChanged(nameof(HasResults));
        SetEmptyState(Results.Count == 0 && !string.IsNullOrWhiteSpace(QueryText));
    }

    private void SetEmptyState(bool empty)
    {
        if (!empty)
        {
            _emptyStateTimer?.Stop();
            ShowEmptyState = false;
            return;
        }

        if (ShowEmptyState) return;

        if (_emptyStateTimer is null)
        {
            _emptyStateTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(260)
            };
            _emptyStateTimer.Tick += (_, _) =>
            {
                _emptyStateTimer!.Stop();
                ShowEmptyState = Results.Count == 0 && !string.IsNullOrWhiteSpace(QueryText);
            };
        }

        _emptyStateTimer.Stop();
        _emptyStateTimer.Start();
    }

    private async Task EnrichItemAsync(LauncherResultItemVm vm, CancellationToken ct)
    {
        if (!vm.IsFileSystemItem || ct.IsCancellationRequested)
        {
            return;
        }

        Task<ImageSource?> iconTask = _iconCache.GetIconAsync(vm.ItemKey, vm.IsDir, ct);
        Task<FileMetadataResult?> metaTask = _metadataEnricher.GetMetadataAsync(vm.ItemKey, vm.IsDir, ct);

        await Task.WhenAll(iconTask, metaTask).ConfigureAwait(false);
        if (ct.IsCancellationRequested) return;

        ImageSource? icon = await iconTask.ConfigureAwait(false);
        FileMetadataResult? meta = await metaTask.ConfigureAwait(false);
        string? metaText = FormatMetadata(meta, vm.IsDir);

        _ = _dispatcher.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested) return;
            if (icon is not null) vm.IconSource = icon;
            if (metaText is not null) vm.MetadataText = metaText;
        });
    }

    private static string? FormatMetadata(FileMetadataResult? meta, bool isDir)
    {
        if (meta is not { } m) return null;
        string timeText = m.ModifiedLocal is { } dt ? dt.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture) : string.Empty;
        if (isDir)
        {
            return string.IsNullOrEmpty(timeText) ? "文件夹" : timeText;
        }

        string sizeText = m.SizeBytes is { } b ? FormatBytes(b) : string.Empty;
        return string.IsNullOrEmpty(sizeText) ? timeText : $"{sizeText} · {timeText}";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.#} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.##} GB";
    }

    private void OnIpcStateChanged(IpcConnectionState state)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            if (state == IpcConnectionState.Connected)
            {
                _uacDeclined = false;
                if (!string.IsNullOrWhiteSpace(QueryText))
                {
                    TriggerSearch(QueryText);
                }
            }

            UpdateBannerState();
        });
    }

    private void OnIndexProgress(IndexProgressEvent evt)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            _isIndexing = evt.Percent < 100;
            if (_isIndexing)
            {
                StatusBannerText = $"正在扫描 {evt.DriveLetter} ({evt.ScannedCount:N0} 项 · {evt.Percent}%) — 应用与本地热表已就绪";
                ShowStatusBanner = true;
                CanRetryElevation = false;
            }
        });
    }

    private void OnIndexReady(IndexReadyEvent evt)
    {
        _ = _dispatcher.InvokeAsync(() =>
        {
            _isIndexing = false;
            UpdateBannerState();
            if (!string.IsNullOrWhiteSpace(QueryText))
            {
                TriggerSearch(QueryText);
            }
        });
    }

    private void UpdateBannerState()
    {
        if (_ipcClient.ConnectionState == IpcConnectionState.Connected)
        {
            if (!_isIndexing)
            {
                ShowStatusBanner = false;
                CanRetryElevation = false;
            }

            return;
        }

        if (_uacDeclined)
        {
            StatusBannerText = "未授予管理员权限（已降级为应用 / 计算器 / 热表模式）";
            ShowStatusBanner = true;
            CanRetryElevation = true;
        }
        else
        {
            StatusBannerText = "正在连接本地 NTFS 索引服务…（应用 / 计算器可正常使用）";
            ShowStatusBanner = true;
            CanRetryElevation = false;
        }
    }

    public async Task<string> BuildDiagnosticReportAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine("SnapFind Diagnostic Report (M1)");
        sb.AppendLine("-------------------------------");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS Build     : {Environment.OSVersion.Version}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"IPC State    : {_ipcClient.ConnectionState} (pipe: {_ipcClient.ActivePipeName ?? "-"})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"HotKey       : {HotKeyHint}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Frecency Hot : {_frecency.Count} entries");

        if (_ipcClient.ConnectionState == IpcConnectionState.Connected)
        {
            try
            {
                long start = Stopwatch.GetTimestamp();
                StatusResponse status = await _ipcClient.GetStatusAsync().ConfigureAwait(false);
                _lastPipeRttMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                sb.AppendLine(CultureInfo.InvariantCulture, $"Pipe RTT     : {_lastPipeRttMs:0.00} ms");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Service Mode : {status.ServiceMode}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Total Files  : {status.TotalEntries:N0}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"Service RAM  : {status.WorkingSetBytes / (1024.0 * 1024.0):0.0} MB");
                foreach (VolumeStatusDto v in status.Volumes)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  Volume {v.DriveLetter,-3} : {v.State} | {v.EntryCount:N0} items | Snapshot={v.SnapshotHit} | {v.StartupMs} ms {v.ErrorMessage}");
                }
            }
            catch (Exception ex)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"IPC Status   : Error ({ex.Message})");
            }
        }

        if (_getDegradationLogs is not null)
        {
            IReadOnlyList<string> logs = _getDegradationLogs();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Win32 Degradations ({logs.Count}):");
            foreach (string log in logs)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {log}");
            }
        }

        if (_getPluginDiagnostics is not null)
        {
            sb.AppendLine("Config & Plugins:");
            foreach (string line in _getPluginDiagnostics())
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  {line}");
            }
        }

        return sb.ToString();
    }

    public ValueTask DisposeAsync()
    {
        _ipcClient.ConnectionStateChanged -= OnIpcStateChanged;
        _ipcClient.IndexProgressReceived -= OnIndexProgress;
        _ipcClient.IndexReadyReceived -= OnIndexReady;
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        return ValueTask.CompletedTask;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
