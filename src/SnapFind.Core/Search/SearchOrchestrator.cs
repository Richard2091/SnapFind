using System.Collections.Concurrent;
using System.Diagnostics;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Metadata;
using SnapFind.Core.Search.Sorting;
using SnapFind.PluginSdk;
using SnapFind.Protocol;

namespace SnapFind.Core.Search;

public sealed record UnifiedSearchItem(
    string ItemKey,
    string Title,
    string Subtitle,
    bool IsDir,
    double FinalScore,
    string SourceKind,
    int[][] MatchRanges,
    ISnapFindPlugin? OwnerPlugin = null,
    SearchResultItem? PluginPayload = null);

public sealed record SearchBatchResult(
    int BatchNumber,
    IReadOnlyList<UnifiedSearchItem> Items,
    double ElapsedMs,
    bool IsFinal);

/// <summary>
/// 3-batch progressive streaming recall &amp; unified Frecency re-ranking orchestrator.
/// </summary>
public sealed class SearchOrchestrator
{
    public const int MaxDisplayResults = 50;
    private static readonly TimeSpan IpcHardTimeout = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan PluginHardTimeout = TimeSpan.FromMilliseconds(500);
    private const int PluginCircuitBreakThreshold = 3;
    private static readonly TimeSpan ModifiedTimeProbeBudget = TimeSpan.FromMilliseconds(40);
    private static readonly SortingSettings DefaultSorting = new();

    private readonly FrecencyStore _frecency;
    private readonly SnapFindIpcClient? _ipcClient;
    private readonly IReadOnlyList<ISnapFindPlugin> _builtInPlugins;
    private readonly IReadOnlyList<ISnapFindPlugin> _extensionPlugins;
    private readonly ConcurrentDictionary<string, int> _pluginFailureCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<SortingSettings> _getSorting;
    private readonly FileTimestampCache? _timestamps;
    private readonly SearchResultSorter _sorter;

    public SearchOrchestrator(
        FrecencyStore frecency,
        SnapFindIpcClient? ipcClient,
        IReadOnlyList<ISnapFindPlugin> builtInPlugins,
        IReadOnlyList<ISnapFindPlugin>? extensionPlugins = null,
        Func<SortingSettings>? sortingProvider = null,
        FileTimestampCache? timestamps = null)
    {
        _frecency = frecency;
        _ipcClient = ipcClient;
        _builtInPlugins = builtInPlugins;
        _extensionPlugins = extensionPlugins ?? [];
        _getSorting = sortingProvider ?? (static () => DefaultSorting);
        _timestamps = timestamps;
        _sorter = new SearchResultSorter(frecency, timestamps);
    }

    public static void ParseFilterPrefix(string rawTrimmed, out string effectiveQuery, out SearchFilter filter)
    {
        if (rawTrimmed.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
        {
            filter = SearchFilter.Folder;
            effectiveQuery = rawTrimmed["folder:".Length..].Trim();
            return;
        }

        if (rawTrimmed.StartsWith("f:", StringComparison.OrdinalIgnoreCase))
        {
            filter = SearchFilter.Folder;
            effectiveQuery = rawTrimmed["f:".Length..].Trim();
            return;
        }

        if (rawTrimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            filter = SearchFilter.File;
            effectiveQuery = rawTrimmed["file:".Length..].Trim();
            return;
        }

        filter = SearchFilter.All;
        effectiveQuery = rawTrimmed;
    }

    public async Task SearchProgressiveAsync(
        string rawQuery,
        Action<SearchBatchResult> onBatch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onBatch);
        long start = Stopwatch.GetTimestamp();
        string trimmed = rawQuery.Trim();
        ParseFilterPrefix(trimmed, out string effectiveQuery, out SearchFilter filter);
        bool hasFilterPrefix = filter != SearchFilter.All;
        bool isCommandPrefix = !hasFilterPrefix && (trimmed.StartsWith('=') || trimmed.StartsWith('>'));

        var merged = new Dictionary<string, UnifiedSearchItem>(StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------------
        // Batch 1 (0-5 ms): Local Frecency hot table + in-memory built-in plugins
        // ---------------------------------------------------------------------
        IReadOnlyList<HotMatch> hotHits = isCommandPrefix
            ? []
            : _frecency.QueryHot(effectiveQuery, maxResults: 25);

        foreach (HotMatch hot in hotHits)
        {
            if (hasFilterPrefix && !FrecencyStore.IsLocalFileSystemPath(hot.Entry.ItemKey)) continue;
            if (filter == SearchFilter.Folder && !hot.Entry.IsDir) continue;
            if (filter == SearchFilter.File && hot.Entry.IsDir) continue;

            var item = new UnifiedSearchItem(
                hot.Entry.ItemKey,
                hot.Entry.Title,
                hot.Entry.Subtitle,
                hot.Entry.IsDir,
                hot.Score,
                hot.Entry.Kind,
                ComputeSimpleRanges(hot.Entry.Title, effectiveQuery));
            merged[item.ItemKey] = item;
        }

        if (!hasFilterPrefix)
        {
            List<UnifiedSearchItem> builtInItems = await QueryPluginsSafeAsync(_builtInPlugins, rawQuery, trimmed, cancellationToken)
                .ConfigureAwait(false);
            MergeItems(merged, builtInItems);
        }

        bool isFinalBatch1 = isCommandPrefix || string.IsNullOrEmpty(effectiveQuery) || _ipcClient?.ConnectionState != IpcConnectionState.Connected;
        onBatch(new SearchBatchResult(
            BatchNumber: 1,
            Items: await RankAsync(merged, effectiveQuery, cancellationToken).ConfigureAwait(false),
            ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
            IsFinal: isFinalBatch1));

        if (isCommandPrefix || string.IsNullOrEmpty(effectiveQuery))
        {
            return;
        }

        // ---------------------------------------------------------------------
        // Batch 2 (5-15 ms, 300 ms hard timeout): SnapFind.Service NTFS Top-150
        // ---------------------------------------------------------------------
        HashSet<string> serviceConfirmedKeys = new(StringComparer.OrdinalIgnoreCase);
        if (_ipcClient is { ConnectionState: IpcConnectionState.Connected })
        {
            using var ipcCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ipcCts.CancelAfter(IpcHardTimeout);

            try
            {
                SearchResponse resp = await _ipcClient.SearchAsync(new SearchRequest(effectiveQuery, MaxResults: 150, Filter: filter), ipcCts.Token)
                    .ConfigureAwait(false);

                foreach (SearchResultDto dto in resp.Items)
                {
                    string fullPath = Path.Combine(dto.ParentPath, dto.Name);
                    serviceConfirmedKeys.Add(fullPath);

                    double frecencyBoost = _frecency.GetBoost(fullPath);
                    double exactBonus = string.Equals(Path.GetFileNameWithoutExtension(dto.Name), effectiveQuery, StringComparison.OrdinalIgnoreCase) ? 150 : 0;
                    double finalScore = dto.BaseScore + frecencyBoost + exactBonus;

                    var candidate = new UnifiedSearchItem(
                        fullPath,
                        dto.Name,
                        dto.ParentPath,
                        dto.IsDir,
                        finalScore,
                        dto.IsDir ? "folder" : "file",
                        dto.MatchRanges);

                    if (!merged.TryGetValue(fullPath, out UnifiedSearchItem? existing) || candidate.FinalScore > existing.FinalScore)
                    {
                        merged[fullPath] = candidate;
                    }
                }

                // Lazily prune local Frecency entries that weren't confirmed by the live NTFS index.
                List<string> unconfirmedLocal = hotHits
                    .Select(h => h.Entry.ItemKey)
                    .Where(k => FrecencyStore.IsLocalFileSystemPath(k) && !serviceConfirmedKeys.Contains(k))
                    .Take(10)
                    .ToList();

                if (unconfirmedLocal.Count > 0)
                {
                    _ = _frecency.PruneMissingLocalPathsAsync(unconfirmedLocal, CancellationToken.None);
                }

                onBatch(new SearchBatchResult(
                    BatchNumber: 2,
                    Items: await RankAsync(merged, effectiveQuery, cancellationToken).ConfigureAwait(false),
                    ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
                    IsFinal: hasFilterPrefix || _extensionPlugins.Count == 0));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 300ms IPC timeout: keep Batch 1 results smoothly without failing.
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Transient IPC failure: degrade silently to Batch 1 results.
            }
        }

        // ---------------------------------------------------------------------
        // Batch 3 (async, 500 ms timeout + circuit breaker): Extension plugins
        // ---------------------------------------------------------------------
        if (!hasFilterPrefix && _extensionPlugins.Count > 0)
        {
            List<UnifiedSearchItem> extItems = await QueryPluginsSafeAsync(_extensionPlugins, rawQuery, trimmed, cancellationToken)
                .ConfigureAwait(false);
            if (extItems.Count > 0)
            {
                MergeItems(merged, extItems);
            }

            onBatch(new SearchBatchResult(
                BatchNumber: 3,
                Items: await RankAsync(merged, effectiveQuery, cancellationToken).ConfigureAwait(false),
                ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
                IsFinal: true));
        }
    }

    /// <summary>
    /// Shared file-system progressive recall (Frecency local files/folders + backend NTFS index),
    /// excluding non-filesystem plugins (calc, system commands, apps) for file dialog Quick Switch.
    /// </summary>
    public async Task SearchFileSystemProgressiveAsync(
        string rawQuery,
        SearchFilter filter,
        Action<SearchBatchResult> onBatch,
        CancellationToken cancellationToken,
        int maxResults = 40)
    {
        ArgumentNullException.ThrowIfNull(onBatch);
        long start = Stopwatch.GetTimestamp();
        string trimmed = rawQuery.Trim();
        var merged = new Dictionary<string, UnifiedSearchItem>(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<HotMatch> hotHits = _frecency.QueryHot(trimmed, maxResults: 25);
        foreach (HotMatch hot in hotHits)
        {
            if (!FrecencyStore.IsLocalFileSystemPath(hot.Entry.ItemKey)) continue;
            if (filter == SearchFilter.Folder && !hot.Entry.IsDir) continue;
            if (filter == SearchFilter.File && hot.Entry.IsDir) continue;

            var item = new UnifiedSearchItem(
                hot.Entry.ItemKey,
                hot.Entry.Title,
                hot.Entry.Subtitle,
                hot.Entry.IsDir,
                hot.Score,
                hot.Entry.IsDir ? "folder" : "file",
                ComputeSimpleRanges(hot.Entry.Title, trimmed));
            merged[item.ItemKey] = item;
        }

        bool canQueryIpc = !string.IsNullOrEmpty(trimmed) && _ipcClient is { ConnectionState: IpcConnectionState.Connected };
        onBatch(new SearchBatchResult(
            BatchNumber: 1,
            Items: await RankAsync(merged, trimmed, cancellationToken).ConfigureAwait(false),
            ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
            IsFinal: !canQueryIpc));

        if (!canQueryIpc || _ipcClient is null)
        {
            return;
        }

        using var ipcCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ipcCts.CancelAfter(IpcHardTimeout);

        try
        {
            SearchResponse resp = await _ipcClient.SearchAsync(
                new SearchRequest(trimmed, MaxResults: maxResults, Filter: filter),
                ipcCts.Token).ConfigureAwait(false);

            foreach (SearchResultDto dto in resp.Items)
            {
                string fullPath = Path.Combine(dto.ParentPath, dto.Name);
                double frecencyBoost = _frecency.GetBoost(fullPath);
                double exactBonus = string.Equals(Path.GetFileNameWithoutExtension(dto.Name), trimmed, StringComparison.OrdinalIgnoreCase) ? 150 : 0;
                double finalScore = dto.BaseScore + frecencyBoost + exactBonus;

                var candidate = new UnifiedSearchItem(
                    fullPath,
                    dto.Name,
                    dto.ParentPath,
                    dto.IsDir,
                    finalScore,
                    dto.IsDir ? "folder" : "file",
                    dto.MatchRanges);

                if (!merged.TryGetValue(fullPath, out UnifiedSearchItem? existing) || candidate.FinalScore > existing.FinalScore)
                {
                    merged[fullPath] = candidate;
                }
            }

            onBatch(new SearchBatchResult(
                BatchNumber: 2,
                Items: await RankAsync(merged, trimmed, cancellationToken).ConfigureAwait(false),
                ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
                IsFinal: true));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task<List<UnifiedSearchItem>> QueryPluginsSafeAsync(
        IReadOnlyList<ISnapFindPlugin> plugins,
        string rawQuery,
        string trimmed,
        CancellationToken cancellationToken)
    {
        if (plugins.Count == 0)
        {
            return [];
        }

        var query = new SearchQuery(rawQuery, trimmed);
        var tasks = plugins.Select(async plugin =>
        {
            string id = plugin.Metadata.Id;
            if (_pluginFailureCounts.TryGetValue(id, out int fails) && fails >= PluginCircuitBreakThreshold)
            {
                return [];
            }

            using var pluginCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            pluginCts.CancelAfter(PluginHardTimeout);

            try
            {
                IReadOnlyList<SearchResultItem> items = await plugin.QueryAsync(query, pluginCts.Token).ConfigureAwait(false);
                _pluginFailureCounts[id] = 0;

                List<UnifiedSearchItem> mapped = new(items.Count);
                foreach (SearchResultItem item in items)
                {
                    double boost = _frecency.GetBoost(item.ItemKey);
                    mapped.Add(new UnifiedSearchItem(
                        item.ItemKey,
                        item.Title,
                        item.Subtitle,
                        false,
                        item.BaseScore + boost,
                        item.IconKey ?? "plugin",
                        ComputeSimpleRanges(item.Title, trimmed),
                        plugin,
                        item));
                }

                return mapped;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                _pluginFailureCounts.AddOrUpdate(id, 1, static (_, c) => c + 1);
                return [];
            }
        });

        List<UnifiedSearchItem>[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
        List<UnifiedSearchItem> all = [];
        foreach (List<UnifiedSearchItem> list in results)
        {
            all.AddRange(list);
        }

        return all;
    }

    private static void MergeItems(Dictionary<string, UnifiedSearchItem> merged, IEnumerable<UnifiedSearchItem> incoming)
    {
        foreach (UnifiedSearchItem item in incoming)
        {
            if (!merged.TryGetValue(item.ItemKey, out UnifiedSearchItem? existing) || item.FinalScore > existing.FinalScore)
            {
                merged[item.ItemKey] = item;
            }
        }
    }

    /// <summary>
    /// Applies the user's type priority + global rules (see <see cref="SearchResultSorter"/>) and keeps the Top-50.
    /// </summary>
    private async Task<List<UnifiedSearchItem>> RankAsync(
        Dictionary<string, UnifiedSearchItem> merged,
        string query,
        CancellationToken cancellationToken)
    {
        SortingSettings sorting = _getSorting();
        if (_timestamps is not null && merged.Count > 0 && sorting.UsesCriterion(SortCriterion.ModifiedTime))
        {
            await _timestamps.PrefetchAsync(merged.Keys.ToList(), ModifiedTimeProbeBudget, cancellationToken).ConfigureAwait(false);
        }

        return _sorter.Sort(merged.Values, sorting, query, MaxDisplayResults);
    }

    private static int[][] ComputeSimpleRanges(string title, string query)
    {
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(title)) return [];
        int idx = title.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? [[idx, idx + query.Length]] : [];
    }
}
