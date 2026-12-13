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
using SnapFind.Core.Search;
using SnapFind.Core.Service;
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

    private CancellationTokenSource? _searchCts;
    private string _queryText = string.Empty;
    private LauncherResultItemVm? _selectedItem;
    private string _latencyText = string.Empty;
    private string _statusBannerText = string.Empty;
    private bool _showStatusBanner;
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
        Func<IReadOnlyList<string>>? getDegradationLogs = null)
    {
        _dispatcher = dispatcher;
        _orchestrator = orchestrator;
        _frecency = frecency;
        _metadataEnricher = metadataEnricher;
        _iconCache = iconCache;
        _ipcClient = ipcClient;
        _pipeName = pipeName;
        _getDegradationLogs = getDegradationLogs;

        _ipcClient.ConnectionStateChanged += OnIpcStateChanged;
        _ipcClient.IndexProgressReceived += OnIndexProgress;
        _ipcClient.IndexReadyReceived += OnIndexReady;
    }

    public ObservableCollection<LauncherResultItemVm> Results { get; } = [];

    public string QueryText
    {
        get => _queryText;
        set
        {
            if (_queryText != value)
            {
                _queryText = value;
                OnPropertyChanged();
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

    public void MoveSelection(int delta)
    {
        if (Results.Count == 0) return;
        int idx = SelectedItem is null ? -1 : Results.IndexOf(SelectedItem);
        int next = idx < 0 ? 0 : (idx + delta + Results.Count) % Results.Count;
        SelectedItem = Results[next];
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

    private async Task<string> BuildDiagnosticReportAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine("SnapFind Diagnostic Report (M1)");
        sb.AppendLine("-------------------------------");
        sb.AppendLine(CultureInfo.InvariantCulture, $"OS Build     : {Environment.OSVersion.Version}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"IPC State    : {_ipcClient.ConnectionState}");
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
