using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Search;
using SnapFind.Platform.Win32.Explorer;
using SnapFind.Protocol;

namespace SnapFind.App.ViewModels;

public sealed record ExplorerMiniItem(string Name, string FullPath, bool IsDir);

public sealed class ExplorerMiniSearchViewModel : INotifyPropertyChanged
{
    private readonly Dispatcher _dispatcher;
    private readonly ExplorerWindowService _explorerService;
    private readonly SnapFindIpcClient _ipcClient;
    private readonly FrecencyStore _frecency;

    private CancellationTokenSource? _searchCts;
    private nint _explorerHwnd;
    private string _scopePath = string.Empty;
    private string _queryText = string.Empty;
    private ExplorerMiniItem? _selectedItem;

    public ExplorerMiniSearchViewModel(
        Dispatcher dispatcher,
        ExplorerWindowService explorerService,
        SnapFindIpcClient ipcClient,
        FrecencyStore frecency)
    {
        _dispatcher = dispatcher;
        _explorerService = explorerService;
        _ipcClient = ipcClient;
        _frecency = frecency;
    }

    public ObservableCollection<ExplorerMiniItem> Items { get; } = [];
    public string ScopePath => _scopePath;
    public nint ExplorerHwnd => _explorerHwnd;

    public string QueryText
    {
        get => _queryText;
        set
        {
            if (_queryText != value)
            {
                _queryText = value;
                OnPropertyChanged();
                _ = SearchScopedAsync(value);
            }
        }
    }

    public ExplorerMiniItem? SelectedItem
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

    public string ScopeLabel => string.IsNullOrEmpty(_scopePath) ? "当前桌面" : Path.GetFileName(_scopePath) is { Length: > 0 } n ? n : _scopePath;

    public event Action? RequestCloseAndRestoreFocus;
    public event Action<string>? RequestExpandToMainLauncher;
    public event PropertyChangedEventHandler? PropertyChanged;

    public void BeginSession(nint explorerHwnd, string initialText)
    {
        _explorerHwnd = explorerHwnd;
        _scopePath = string.Empty;
        OnPropertyChanged(nameof(ScopeLabel));

        _queryText = initialText;
        OnPropertyChanged(nameof(QueryText));
        Items.Clear();
        SelectedItem = null;
    }

    public async Task ResolveScopeAndSearchAsync()
    {
        nint explorerHwnd = _explorerHwnd;
        string? resolved = await _explorerService.GetActiveExplorerPathAsync(explorerHwnd).ConfigureAwait(true);
        _scopePath = resolved ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        OnPropertyChanged(nameof(ScopeLabel));

        await SearchScopedAsync(_queryText).ConfigureAwait(true);
    }

    public async Task PrepareAsync(nint explorerHwnd, string initialText)
    {
        BeginSession(explorerHwnd, initialText);
        await ResolveScopeAndSearchAsync().ConfigureAwait(true);
    }

    public async Task SearchScopedAsync(string rawQuery)
    {
        CancellationTokenSource? prev = Interlocked.Exchange(ref _searchCts, new CancellationTokenSource());
        prev?.Cancel();
        prev?.Dispose();
        CancellationToken ct = _searchCts!.Token;

        string q = rawQuery.Trim();
        List<ExplorerMiniItem> hits = [];

        try
        {
            if (SearchOrchestrator.IsDrivePath(q))
            {
                Items.Clear();
                SelectedItem = null;
            }
            if (await SearchOrchestrator.ResolvePathAsync(q, ct).ConfigureAwait(false) is { } exact)
            {
                hits.Add(new ExplorerMiniItem(exact.Title, exact.ItemKey, exact.IsDir));
            }
            else if (!string.IsNullOrEmpty(q) &&
                _ipcClient.ConnectionState == IpcConnectionState.Connected &&
                !string.IsNullOrEmpty(_scopePath))
            {
                using var ipcCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ipcCts.CancelAfter(250);
                try
                {
                    SearchResponse resp = await _ipcClient.SearchAsync(
                        new SearchRequest(q, ScopePath: _scopePath, MaxResults: 15),
                        ipcCts.Token).ConfigureAwait(false);

                    foreach (SearchResultDto dto in resp.Items)
                    {
                        hits.Add(new ExplorerMiniItem(dto.Name, Path.Combine(dto.ParentPath, dto.Name), dto.IsDir));
                    }
                }
                catch
                {
                    // Fall back seamlessly to local directory scan below.
                }
            }

            if (hits.Count == 0 && !string.IsNullOrEmpty(_scopePath) && Directory.Exists(_scopePath))
            {
                hits = EnumerateCurrentDirectoryFallback(_scopePath, q);
            }

            if (ct.IsCancellationRequested) return;

            _ = _dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                Items.Clear();
                foreach (ExplorerMiniItem item in hits)
                {
                    Items.Add(item);
                }

                SelectedItem = Items.Count > 0 ? Items[0] : null;
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void MoveSelection(int delta)
    {
        if (Items.Count == 0) return;
        int idx = SelectedItem is null ? -1 : Items.IndexOf(SelectedItem);
        int next = idx < 0 ? 0 : (idx + delta + Items.Count) % Items.Count;
        SelectedItem = Items[next];
    }

    public void ExecuteSelected()
    {
        ExplorerMiniItem? item = SelectedItem ?? (Items.Count > 0 ? Items[0] : null);
        if (item is null)
        {
            RequestCloseAndRestoreFocus?.Invoke();
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
            string parent = Path.GetDirectoryName(item.FullPath) ?? _scopePath;
            _ = _frecency.RecordLaunchAsync(item.FullPath, item.Name, parent, item.IsDir, item.IsDir ? "folder" : "file");
        }
        catch
        {
        }

        RequestCloseAndRestoreFocus?.Invoke();
    }

    public void ExpandToMainLauncher()
    {
        RequestExpandToMainLauncher?.Invoke(_queryText);
    }

    private static List<ExplorerMiniItem> EnumerateCurrentDirectoryFallback(string dir, string q)
    {
        var results = new List<ExplorerMiniItem>(16);
        try
        {
            int scanned = 0;
            foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
            {
                if (++scanned > 500) break;
                string name = Path.GetFileName(entry);
                if ((string.IsNullOrEmpty(q) || FuzzyMatch.IsMatch(name, q)) && !MachineExclusions.IsExcluded(entry))
                {
                    results.Add(new ExplorerMiniItem(name, entry, Directory.Exists(entry)));
                    if (results.Count >= 12) break;
                }
            }
        }
        catch
        {
        }

        return results;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
