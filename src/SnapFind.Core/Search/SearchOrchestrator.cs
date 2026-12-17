using System.Collections.Concurrent;
using System.Diagnostics;
using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Metadata;
using SnapFind.Core.Plugins;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Settings;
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
    SearchResultItem? PluginPayload = null,
    bool DelegatesExecution = false,
    bool IsHiddenOrSystem = false)
{
    // 查询线程已读取插件元数据，界面展示时无需再次调用插件。
    public string? PluginId { get; init; }
    public bool IsExactTool => !DelegatesExecution && PluginId == "snapfind.system" &&
                               PluginPayload is { } payload && CommonToolMatch.IsExact(payload.BaseScore);
}

public sealed record SearchBatchResult(
    int BatchNumber,
    IReadOnlyList<UnifiedSearchItem> Items,
    double ElapsedMs,
    bool IsFinal)
{
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// 3-batch progressive streaming recall &amp; unified Frecency re-ranking orchestrator.
/// </summary>
public sealed class SearchOrchestrator
{
    public const int MaxDisplayResults = 50;
    private static readonly TimeSpan IpcHardTimeout = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan AdvancedSearchTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan PluginHardTimeout = TimeSpan.FromMilliseconds(500);
    private const int PluginCircuitBreakThreshold = 3;
    private static readonly TimeSpan PluginCircuitCooldown = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ModifiedTimeProbeBudget = TimeSpan.FromMilliseconds(40);
    private static readonly AppSettings DefaultSettings = new();
    private static readonly CommonToolDefinition SettingsTool = CommonToolRegistry.BuiltIns.Single(tool => tool.Id == "opt");

    private readonly FrecencyStore _frecency;
    private readonly SnapFindIpcClient? _ipcClient;
    private readonly IReadOnlyList<ISnapFindPlugin> _builtInPlugins;
    private volatile IReadOnlyList<ISnapFindPlugin> _extensionPlugins;
    private readonly ConcurrentDictionary<string, int> _pluginFailureCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _pluginBrokenUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _pluginLastErrors = new(StringComparer.OrdinalIgnoreCase);
    private volatile int _emptyQueryRecentLimit;
    private volatile int _launcherResultLimit = MaxDisplayResults;
    private readonly Func<AppSettings> _getSettings;
    private readonly Func<SortingSettings> _getSorting;
    private readonly FileTimestampCache? _timestamps;
    private readonly SearchResultSorter _sorter;

    public SearchOrchestrator(
        FrecencyStore frecency,
        SnapFindIpcClient? ipcClient,
        IReadOnlyList<ISnapFindPlugin> builtInPlugins,
        IReadOnlyList<ISnapFindPlugin>? extensionPlugins = null,
        Func<SortingSettings>? sortingProvider = null,
        FileTimestampCache? timestamps = null,
        Func<AppSettings>? settingsProvider = null)
    {
        _frecency = frecency;
        _ipcClient = ipcClient;
        _builtInPlugins = builtInPlugins;
        _extensionPlugins = extensionPlugins ?? [];
        _getSettings = settingsProvider ?? (static () => DefaultSettings);
        _getSorting = sortingProvider ?? (() => _getSettings().Sorting);
        _timestamps = timestamps;
        _sorter = new SearchResultSorter(frecency, timestamps);
    }

    /// <summary>Raised once when a plugin trips the circuit breaker (id, last error message).</summary>
    public event Action<string, string>? PluginCircuitOpened;

    public IReadOnlyList<ISnapFindPlugin> ExtensionPlugins => _extensionPlugins;

    /// <summary>
    /// Number of recently used Frecency items <see cref="SearchProgressiveAsync"/> lists when there is no search
    /// term (empty box, or a bare <c>f:</c> / <c>file:</c> prefix). 0 (the default) lists none.
    /// </summary>
    public int EmptyQueryRecentLimit
    {
        get => _emptyQueryRecentLimit;
        set => _emptyQueryRecentLimit = Math.Clamp(value, 0, MaxDisplayResults);
    }

    public int LauncherResultLimit
    {
        get => _launcherResultLimit;
        set => _launcherResultLimit = Math.Clamp(value, 1, MaxDisplayResults);
    }

    /// <summary>Swaps in third-party plugins once background loading finishes.</summary>
    public void SetExtensionPlugins(IReadOnlyList<ISnapFindPlugin> plugins) => _extensionPlugins = plugins ?? [];

    /// <summary>Per-plugin failure summary for the &gt;diag report.</summary>
    public IReadOnlyList<string> GetPluginFaultSummaries()
    {
        long now = Stopwatch.GetTimestamp();
        return _pluginLastErrors
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv =>
            {
                int fails = _pluginFailureCounts.TryGetValue(kv.Key, out int f) ? f : 0;
                bool open = _pluginBrokenUntil.TryGetValue(kv.Key, out long until) && now < until;
                return $"{kv.Key}: consecutiveFailures={fails}{(open ? " [circuit open]" : string.Empty)} last=\"{kv.Value}\"";
            })
            .ToList();
    }

    public static void ParseFilterPrefix(
        string rawTrimmed, out string effectiveQuery, out SearchFilter filter, AppSettings? settings = null)
    {
        if (settings?.EnableFolderFilter != false && rawTrimmed.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
        {
            filter = SearchFilter.Folder;
            effectiveQuery = rawTrimmed["folder:".Length..].Trim();
            return;
        }

        if (settings?.EnableFolderFilter != false && rawTrimmed.StartsWith("f:", StringComparison.OrdinalIgnoreCase) &&
            !Path.IsPathFullyQualified(rawTrimmed))
        {
            filter = SearchFilter.Folder;
            effectiveQuery = rawTrimmed["f:".Length..].Trim();
            return;
        }

        if (settings?.EnableFileFilter != false && rawTrimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            filter = SearchFilter.File;
            effectiveQuery = rawTrimmed["file:".Length..].Trim();
            return;
        }

        filter = SearchFilter.All;
        effectiveQuery = rawTrimmed;
    }

    public static bool IsCommandQuery(string trimmed, AppSettings settings)
        => (settings.EnableCalculator && trimmed.StartsWith('=')) ||
           (settings.EnableCommands && trimmed.StartsWith('>'));

    // Also checked at execution time: a setting can change while a previous batch is still visible.
    public bool IsResultEnabled(string itemKey, string query)
    {
        if (itemKey.StartsWith("calc:", StringComparison.Ordinal)) return _getSettings().EnableCalculator;
        if (!itemKey.StartsWith("sys:", StringComparison.Ordinal)) return true;

        AppSettings settings = _getSettings();
        string term = query.Trim();
        bool commandMode = term.StartsWith('>');
        if (commandMode)
        {
            if (!settings.EnableCommands) return false;
            term = term[1..].TrimStart();
        }

        // Matches on the tool name or its "opt" alias share a key with the >settings command.
        bool isOpt = itemKey == "sys:settings" && CommonToolMatch.Score(SettingsTool, term) > 0;
        if (!isOpt && !itemKey.StartsWith("sys:tool:", StringComparison.Ordinal)) return settings.EnableCommands;

        string id = isOpt ? "opt" : itemKey["sys:tool:".Length..];
        return settings.EnableCommonTools && !settings.DisabledCommonTools.Contains(id, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsDrivePath(string query)
    {
        ReadOnlySpan<char> value = query.AsSpan().Trim().Trim('"');
        return value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/';
    }

    public static Task<UnifiedSearchItem?> ResolvePathAsync(string query, CancellationToken cancellationToken)
    {
        if (!IsDrivePath(query)) return Task.FromResult<UnifiedSearchItem?>(null);
        return Task.Run<UnifiedSearchItem?>(() =>
        {
            try
            {
                string path = Path.GetFullPath(query.Trim().Trim('"'));
                if (MachineExclusions.IsExcluded(path)) return null;
                if (Directory.Exists(path)) return PathResult(Path.TrimEndingDirectorySeparator(path), true);
                if (File.Exists(path)) return PathResult(path, false);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
            {
                // 无效路径继续按普通关键词搜索。
            }
            return null;
        }, cancellationToken);
    }

    private static UnifiedSearchItem PathResult(string path, bool isDir)
    {
        string name = Path.GetFileName(path);
        return new UnifiedSearchItem(path, name.Length == 0 ? path : name, Path.GetDirectoryName(path) ?? path,
            isDir, 100, isDir ? "folder" : "file", []);
    }

    public async Task SearchProgressiveAsync(
        string rawQuery,
        Action<SearchBatchResult> onBatch,
        CancellationToken cancellationToken,
        AdvancedSearchFilter? advanced = null,
        string? scopePath = null)
    {
        ArgumentNullException.ThrowIfNull(onBatch);
        long start = Stopwatch.GetTimestamp();
        string trimmed = rawQuery.Trim();
        AppSettings settings = _getSettings();
        IReadOnlyList<ISnapFindPlugin> extensions = _extensionPlugins;

        // Truncate only the display copy. Later batches must still rank against all earlier candidates.
        void ShowBatch(SearchBatchResult batch)
        {
            if (cancellationToken.IsCancellationRequested) return;
            int limit = _launcherResultLimit;
            onBatch(batch.Items.Count <= limit ? batch : batch with { Items = batch.Items.Take(limit).ToArray() });
        }

        // Only the index can verify all file constraints. Never emit unchecked
        // history, plugins, or a direct path result while filters are active.
        if (advanced is not null || !string.IsNullOrWhiteSpace(scopePath))
        {
            ParseFilterPrefix(trimmed, out string term, out SearchFilter prefix, settings);
            var request = new SearchRequest(term, scopePath, Filter: SearchFilter.File, Advanced: advanced ?? new());
            ShowBatch(prefix == SearchFilter.Folder
                ? new SearchBatchResult(1, [], 0, true) { ErrorMessage = "筛选仅适用于文件，请移除文件夹前缀" }
                : await SearchAdvancedAsync(request, cancellationToken).ConfigureAwait(false));
            return;
        }

        // ---------------------------------------------------------------------
        // Prefix-trigger mode ("gh snapfind"): exclusive to the plugins owning that
        // trigger. Triggered plugins (incl. every script plugin) never take part in
        // un-prefixed global typing.
        // ---------------------------------------------------------------------
        List<(ISnapFindPlugin Plugin, SearchQuery Query)> triggered = [];
        foreach (ISnapFindPlugin plugin in extensions)
        {
            if (plugin.Metadata.TriggerKeywords.Count > 0 &&
                PluginTriggerMatcher.TryMatch(plugin.Metadata.TriggerKeywords, rawQuery, out string trigger, out string remainder))
            {
                triggered.Add((plugin, new SearchQuery(rawQuery, remainder, trigger)));
            }
        }

        if (triggered.Count > 0)
        {
            var triggeredMerged = new Dictionary<string, UnifiedSearchItem>(StringComparer.OrdinalIgnoreCase);
            MergeItems(triggeredMerged, await QueryPluginsSafeAsync(triggered, delegatesExecution: true, cancellationToken).ConfigureAwait(false));
            ShowBatch(new SearchBatchResult(
                BatchNumber: 1,
                Items: TopSorted(triggeredMerged),
                ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
                IsFinal: true));
            return;
        }

        List<ISnapFindPlugin> globalExtensions = extensions.Where(p => p.Metadata.TriggerKeywords.Count == 0).ToList();
        ParseFilterPrefix(trimmed, out string effectiveQuery, out SearchFilter filter, settings);
        if (await ResolvePathAsync(effectiveQuery, cancellationToken).ConfigureAwait(false) is { } exact)
        {
            bool matches = filter == SearchFilter.All || (filter == SearchFilter.Folder) == exact.IsDir;
            ShowBatch(new SearchBatchResult(1, matches ? [exact] : [], Stopwatch.GetElapsedTime(start).TotalMilliseconds, true));
            return;
        }
        bool hasFilterPrefix = filter != SearchFilter.All;
        bool isCommandPrefix = IsCommandQuery(trimmed, settings);

        var merged = new Dictionary<string, UnifiedSearchItem>(StringComparer.OrdinalIgnoreCase);

        // ---------------------------------------------------------------------
        // Batch 1 (0-5 ms): Local Frecency hot table + in-memory built-in plugins
        // ---------------------------------------------------------------------
        // No search term: the hot table doubles as the "recent" list, capped by the user's setting
        // (0 hides it). Ask for every entry so the f:/file: filter below can still fill the quota.
        bool isRecentList = !isCommandPrefix && string.IsNullOrEmpty(effectiveQuery);
        int recentLimit = _emptyQueryRecentLimit;
        IReadOnlyList<HotMatch> hotHits = isCommandPrefix || (isRecentList && recentLimit == 0)
            ? []
            : _frecency.QueryHot(effectiveQuery, maxResults: isRecentList ? int.MaxValue : 25);

        int recentAdded = 0;
        foreach (HotMatch hot in hotHits)
        {
            if (!IsResultEnabled(hot.Entry.ItemKey, trimmed)) continue;
            bool localPath = FrecencyStore.IsLocalFileSystemPath(hot.Entry.ItemKey);
            if (hasFilterPrefix && !localPath) continue;
            if (localPath && MachineExclusions.IsExcluded(hot.Entry.ItemKey)) continue;
            if (filter == SearchFilter.Folder && !hot.Entry.IsDir) continue;
            if (filter == SearchFilter.File && hot.Entry.IsDir) continue;
            if (isRecentList && recentAdded++ >= recentLimit) break;

            var item = new UnifiedSearchItem(
                hot.Entry.ItemKey,
                hot.Entry.Title,
                hot.Entry.Subtitle,
                hot.Entry.IsDir,
                hot.Score,
                hot.Entry.Kind,
                FuzzyMatch.Find(hot.Entry.Title, effectiveQuery));
            merged[item.ItemKey] = item;
        }

        if (!hasFilterPrefix)
        {
            var builtInQuery = new SearchQuery(rawQuery, trimmed);
            List<UnifiedSearchItem> builtInItems = await QueryPluginsSafeAsync(
                    _builtInPlugins.Where(p => settings.EnableCalculator || p.Metadata.Id != "snapfind.calc")
                        .Select(p => (p, builtInQuery)).ToList(),
                    delegatesExecution: false,
                    cancellationToken)
                .ConfigureAwait(false);
            MergeItems(merged, builtInItems);
        }

        bool isFinalBatch1 = isCommandPrefix || string.IsNullOrEmpty(effectiveQuery) || _ipcClient?.ConnectionState != IpcConnectionState.Connected;
        ShowBatch(new SearchBatchResult(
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
                    UnifiedSearchItem candidate = IndexItem(dto, effectiveQuery);
                    serviceConfirmedKeys.Add(candidate.ItemKey);
                    MergeIndexHit(merged, candidate);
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

                ShowBatch(new SearchBatchResult(
                    BatchNumber: 2,
                    Items: await RankAsync(merged, effectiveQuery, cancellationToken).ConfigureAwait(false),
                    ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
                    IsFinal: hasFilterPrefix || globalExtensions.Count == 0));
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
        if (!hasFilterPrefix && globalExtensions.Count > 0)
        {
            var extQuery = new SearchQuery(rawQuery, trimmed);
            List<UnifiedSearchItem> extItems = await QueryPluginsSafeAsync(
                    globalExtensions.Select(p => (p, extQuery)).ToList(),
                    delegatesExecution: true,
                    cancellationToken)
                .ConfigureAwait(false);
            if (extItems.Count > 0)
            {
                MergeItems(merged, extItems);
            }

            ShowBatch(new SearchBatchResult(
                BatchNumber: 3,
                Items: await RankAsync(merged, effectiveQuery, cancellationToken).ConfigureAwait(false),
                ElapsedMs: Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2),
                IsFinal: true));
        }
    }

    private async Task<SearchBatchResult> SearchAdvancedAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long start = Stopwatch.GetTimestamp();
        SearchBatchResult Finish(IReadOnlyList<UnifiedSearchItem> items, string? error = null) =>
            new(1, items, Stopwatch.GetElapsedTime(start).TotalMilliseconds, true) { ErrorMessage = error };

        if (_ipcClient is not { ConnectionState: IpcConnectionState.Connected })
            return Finish([], "未连接索引服务，暂时无法筛选");

        // Reading file sizes and timestamps can exceed the ordinary typing budget.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(AdvancedSearchTimeout);
        SearchResponse response;
        try
        {
            response = await _ipcClient.SearchAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            return Finish([], "筛选超时，请缩小搜索范围后重试");
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return Finish([], "索引服务查询失败，请稍后重试");
        }

        if (!response.AdvancedApplied)
            return Finish([], "请升级并重启索引服务以使用筛选");

        var merged = new Dictionary<string, UnifiedSearchItem>(StringComparer.OrdinalIgnoreCase);
        foreach (SearchResultDto dto in response.Items)
        {
            if (!dto.IsDir) MergeIndexHit(merged, IndexItem(dto, request.Query));
        }
        return Finish(await RankAsync(merged, request.Query, cancellationToken).ConfigureAwait(false));
    }

    private UnifiedSearchItem IndexItem(SearchResultDto dto, string query)
    {
        string path = Path.Combine(dto.ParentPath, dto.Name);
        double exactBonus = query.Length > 0 && string.Equals(Path.GetFileNameWithoutExtension(dto.Name), query,
            StringComparison.OrdinalIgnoreCase) ? 150 : 0;
        return new UnifiedSearchItem(path, dto.Name, dto.ParentPath, dto.IsDir,
            dto.BaseScore + _frecency.GetBoost(path) + exactBonus, dto.IsDir ? "folder" : "file",
            dto.MatchRanges, IsHiddenOrSystem: dto.IsHiddenOrSystem);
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
        if (await ResolvePathAsync(trimmed, cancellationToken).ConfigureAwait(false) is { } exact)
        {
            // 保存和选目录对话框只能跳到文件所在目录。
            if (filter == SearchFilter.Folder && !exact.IsDir)
                exact = PathResult(exact.Subtitle, true);
            if (!cancellationToken.IsCancellationRequested)
                onBatch(new SearchBatchResult(1, filter == SearchFilter.File && exact.IsDir ? [] : [exact],
                    Stopwatch.GetElapsedTime(start).TotalMilliseconds, true));
            return;
        }
        var merged = new Dictionary<string, UnifiedSearchItem>(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<HotMatch> hotHits = _frecency.QueryHot(trimmed, maxResults: 25);
        foreach (HotMatch hot in hotHits)
        {
            if (!FrecencyStore.IsLocalFileSystemPath(hot.Entry.ItemKey)) continue;
            if (MachineExclusions.IsExcluded(hot.Entry.ItemKey)) continue;
            if (filter == SearchFilter.Folder && !hot.Entry.IsDir) continue;
            if (filter == SearchFilter.File && hot.Entry.IsDir) continue;

            var item = new UnifiedSearchItem(
                hot.Entry.ItemKey,
                hot.Entry.Title,
                hot.Entry.Subtitle,
                hot.Entry.IsDir,
                hot.Score,
                hot.Entry.IsDir ? "folder" : "file",
                FuzzyMatch.Find(hot.Entry.Title, trimmed));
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
                MergeIndexHit(merged, IndexItem(dto, trimmed));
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
        IReadOnlyList<(ISnapFindPlugin Plugin, SearchQuery Query)> targets,
        bool delegatesExecution,
        CancellationToken cancellationToken)
    {
        if (targets.Count == 0)
        {
            return [];
        }

        var tasks = targets.Select(async target =>
        {
            (ISnapFindPlugin plugin, SearchQuery query) = target;
            string id = plugin.Metadata.Id;
            if (IsCircuitOpen(id))
            {
                return [];
            }

            using var pluginCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            pluginCts.CancelAfter(plugin is IPluginQueryTimeoutPolicy policy ? policy.QueryTimeout : PluginHardTimeout);

            try
            {
                IReadOnlyList<SearchResultItem> items = await plugin.QueryAsync(query, pluginCts.Token).ConfigureAwait(false);
                RecordPluginSuccess(id);

                List<UnifiedSearchItem> mapped = new(items.Count);
                string highlightQuery = id == "snapfind.system" && query.QueryText.StartsWith('>')
                    ? query.QueryText[1..].TrimStart()
                    : query.QueryText;
                foreach (SearchResultItem item in items)
                {
                    if (!IsResultEnabled(item.ItemKey, query.RawText)) continue;
                    double boost = _frecency.GetBoost(item.ItemKey);
                    mapped.Add(new UnifiedSearchItem(
                        item.ItemKey,
                        item.Title,
                        item.Subtitle,
                        false,
                        item.BaseScore + boost,
                        item.IconKey ?? "plugin",
                        FuzzyMatch.Find(item.Title, highlightQuery),
                        plugin,
                        item,
                        delegatesExecution) { PluginId = id });
                }

                return mapped;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                RecordPluginFailure(id, ex is OperationCanceledException ? "查询超时" : ex.Message);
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

    private bool IsCircuitOpen(string id)
    {
        // Half-open after the cooldown: one more attempt is allowed; another failure re-opens it.
        return _pluginBrokenUntil.TryGetValue(id, out long until) && Stopwatch.GetTimestamp() < until;
    }

    private void RecordPluginSuccess(string id)
    {
        _pluginFailureCounts[id] = 0;
        _pluginBrokenUntil.TryRemove(id, out _);
    }

    private void RecordPluginFailure(string id, string message)
    {
        _pluginLastErrors[id] = message;
        int fails = _pluginFailureCounts.AddOrUpdate(id, 1, static (_, c) => c + 1);
        if (fails < PluginCircuitBreakThreshold)
        {
            return;
        }

        _pluginBrokenUntil[id] = Stopwatch.GetTimestamp() + (long)(PluginCircuitCooldown.TotalSeconds * Stopwatch.Frequency);
        if (fails == PluginCircuitBreakThreshold)
        {
            PluginCircuitOpened?.Invoke(id, message);
        }
    }

    private static void MergeIndexHit(Dictionary<string, UnifiedSearchItem> merged, UnifiedSearchItem candidate)
    {
        if (!merged.TryGetValue(candidate.ItemKey, out UnifiedSearchItem? existing) || candidate.FinalScore > existing.FinalScore)
        {
            merged[candidate.ItemKey] = candidate;
        }
        else if (candidate.IsHiddenOrSystem && !existing.IsHiddenOrSystem)
        {
            // History carries the stronger score here, but only the index knows file attributes.
            merged[candidate.ItemKey] = existing with { IsHiddenOrSystem = true };
        }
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

        // Only a complete tool name or alias takes precedence over the user's type groups.
        UnifiedSearchItem? command = merged.Values.FirstOrDefault(static item => item.IsExactTool);
        if (command is not null)
        {
            var exact = _sorter.Sort(merged.Values.Where(item => item != command), sorting, query, MaxDisplayResults - 1);
            exact.Insert(0, command);
            return exact;
        }

        // Outside command mode the system plugin returns only tools matching this query.
        // Keep normal ordering unless category grouping would hide every built-in tool.
        static bool IsBuiltInTool(UnifiedSearchItem item) =>
            !item.DelegatesExecution && item.PluginId == "snapfind.system" && item.PluginPayload is not null &&
            !item.ItemKey.StartsWith("sys:tool:plugin:", StringComparison.Ordinal);

        UnifiedSearchItem? bestTool = query.Length == 0 || query.StartsWith('>') ? null
            : merged.Values.Where(IsBuiltInTool).MaxBy(static item => item.PluginPayload!.BaseScore);
        int limit = bestTool is null ? MaxDisplayResults : _launcherResultLimit;
        var results = _sorter.Sort(merged.Values, sorting, query, limit);
        if (bestTool is not null && results.Count > 1 && !results.Exists(IsBuiltInTool))
            results[^1] = bestTool;
        return results;
    }

    /// <summary>
    /// Prefix-trigger mode lists a single plugin's own results, so that plugin's scores stay authoritative:
    /// the user's type priority and global rules only apply to global (un-prefixed) search.
    /// </summary>
    private static List<UnifiedSearchItem> TopSorted(Dictionary<string, UnifiedSearchItem> merged)
    {
        var list = merged.Values.ToList();
        list.Sort(static (a, b) => b.FinalScore.CompareTo(a.FinalScore));
        if (list.Count > MaxDisplayResults)
        {
            list.RemoveRange(MaxDisplayResults, list.Count - MaxDisplayResults);
        }

        return list;
    }
}
