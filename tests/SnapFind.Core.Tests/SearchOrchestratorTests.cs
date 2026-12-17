using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Search;
using SnapFind.Core.Settings;
using SnapFind.Engine;
using SnapFind.Plugins.Apps;
using SnapFind.Plugins.Calc;
using SnapFind.Plugins.SystemCommands;
using SnapFind.PluginSdk;
using SnapFind.Protocol;
using SnapFind.Service;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class SearchOrchestratorTests
{
    private sealed class RecordingEngine : IIndexEngine
    {
        public SearchRequest? Received { get; private set; }

        public async Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
        {
            Received = request;
            if (request.Query.Length == 0)
                await Task.Delay(350, cancellationToken);
            return new SearchResponse([new SearchResultDto("合同.pdf", @"D:\资料", false, 1, [])], 1, 0);
        }

        public StatusResponse GetStatus(string? serviceMode = null) => new MockIndexEngine().GetStatus(serviceMode);
        public Task<ReindexResponse> TriggerReindexAsync(string? driveLetter, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    [Fact]
    public async Task AdvancedSearch_OnlyReturnsIndexHits_AndPassesAllConstraintsEvenWithoutName()
    {
        string pipeName = $"SnapFind.Advanced.{Guid.NewGuid():N}";
        DirectoryInfo dir = Directory.CreateTempSubdirectory("SnapFind_Advanced_");
        var engine = new RecordingEngine();
        await using var host = new PipeServerHost(pipeName, standalone: true, engine);
        using var stop = new CancellationTokenSource();
        Task server = host.RunAsync(host.CreateListeningInstance(), stop.Token);
        try
        {
            await using var client = new SnapFindIpcClient(pipeName);
            await client.ConnectAsync(TimeSpan.FromSeconds(3));
            await using var history = new FrecencyStore(Path.Combine(dir.FullName, "frecency.db"));
            await history.InitializeAsync();
            await history.RecordLaunchAsync(@"D:\其它\旧稿.txt", "旧稿.txt", @"D:\其它", false);
            await using var trigger = new RankedPlugin(triggered: true);
            await using var calc = new CalcPlugin();
            var search = new SearchOrchestrator(history, client, [calc], [trigger]) { EmptyQueryRecentLimit = 10 };
            var filter = new AdvancedSearchFilter
            {
                Extensions = [".pdf", ".docx"], ModifiedFromUtcTicks = 10, ModifiedBeforeUtcTicks = 20,
                MinBytes = 100, MaxBytes = 500
            };
            foreach (string raw in new[] { "", "items 合同", "=1+1", "file: 合同", @"资料\ 合同", Environment.ProcessPath! })
            {
                List<SearchBatchResult> batches = [];
                await search.SearchProgressiveAsync(raw, batches.Add, CancellationToken.None, filter, @"D:\资料");
                SearchBatchResult final = Assert.Single(batches);
                Assert.True(final.IsFinal);
                Assert.Null(final.ErrorMessage);
                Assert.Equal(@"D:\资料\合同.pdf", Assert.Single(final.Items).ItemKey);
                SearchRequest request = Assert.IsType<SearchRequest>(engine.Received);
                Assert.Equal(SearchFilter.File, request.Filter);
                Assert.Equal(@"D:\资料", request.ScopePath);
                Assert.Equal(raw == "file: 合同" ? "合同" : raw, request.Query);
                Assert.Equal(filter.Extensions, request.Advanced?.Extensions);
                Assert.Equal(filter, request.Advanced! with { Extensions = filter.Extensions });
            }
        }
        finally
        {
            await stop.CancelAsync();
            await server;
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AdvancedSearch_OfflineScopeDoesNotFallBackToPlugins_AndRespectsCancellation()
    {
        await using var history = new FrecencyStore(":memory:");
        await using var calc = new CalcPlugin();
        var search = new SearchOrchestrator(history, null, [calc]);
        List<SearchBatchResult> batches = [];
        await search.SearchProgressiveAsync("=1+1", batches.Add, CancellationToken.None, scopePath: @"D:\资料");
        SearchBatchResult final = Assert.Single(batches);
        Assert.True(final.IsFinal);
        Assert.Empty(final.Items);
        Assert.Contains("未连接", final.ErrorMessage);
        batches.Clear();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            search.SearchProgressiveAsync("", batches.Add, new CancellationToken(true), new AdvancedSearchFilter()));
        Assert.Empty(batches);
    }

    [Fact]
    public async Task FilterSwitches_KeepDisabledPrefixesLiteralAndOtherFiltersWorking()
    {
        var settings = new AppSettings { EnableFolderFilter = false };
        await using var history = new FrecencyStore(":memory:");
        await using var extension = new RankedPlugin(triggered: false);
        var search = new SearchOrchestrator(history, null, [], [extension], settingsProvider: () => settings);

        async Task Check(string raw, SearchFilter expected)
        {
            SearchOrchestrator.ParseFilterPrefix(raw, out string query, out SearchFilter filter, settings);
            Assert.Equal(expected, filter);
            Assert.Equal(expected == SearchFilter.All ? raw : "docs", query);
            var batches = new List<SearchBatchResult>();
            await search.SearchProgressiveAsync(raw, batches.Add, CancellationToken.None);
            // A literal query can reach global plugins. An active file filter excludes them.
            Assert.Equal(expected == SearchFilter.All, batches[^1].Items.Any());
        }

        await Check("F: docs", SearchFilter.All);
        await Check("folder:docs", SearchFilter.All);
        await Check("file: docs", SearchFilter.File);
        settings = settings with { EnableFolderFilter = true, EnableFileFilter = false };
        await Check("f:docs", SearchFilter.Folder);
        await Check("FOLDER: docs", SearchFilter.Folder);
        await Check("FILE: docs", SearchFilter.All);
    }

    [Fact]
    public async Task CalculatorAndCommands_WhenDisabled_FallBackToOrdinarySearch()
    {
        var settings = new AppSettings();
        await using var history = new FrecencyStore(":memory:");
        await using var apps = new AppsPlugin { IsCommandQuery = q => SearchOrchestrator.IsCommandQuery(q, settings) };
        apps.SetAppsForTesting([("=1+2", @"C:\Apps\=1+2.lnk")]);
        await using var calc = new CalcPlugin();
        await using var commands = new SystemCommandsPlugin(settingsProvider: () => settings);
        await using var extension = new RankedPlugin(triggered: false);
        var search = new SearchOrchestrator(history, null, [apps, calc, commands], [extension], settingsProvider: () => settings);

        async Task<IReadOnlyList<UnifiedSearchItem>> Find(string raw)
        {
            var batches = new List<SearchBatchResult>();
            await search.SearchProgressiveAsync(raw, batches.Add, CancellationToken.None);
            return batches[^1].Items;
        }

        Assert.Equal("calc:3", Assert.Single(await Find(" =1+2 ")).ItemKey);
        settings = settings with { EnableCalculator = false };
        var ordinary = await Find(" =1+2 ");
        Assert.Contains(ordinary, item => item.SourceKind == "app");
        Assert.DoesNotContain(ordinary, item => item.SourceKind == "calc");
        Assert.Equal("sys:settings", Assert.Single(await Find(">settings")).ItemKey);
        Assert.Contains(await Find("calc"), item => item.ItemKey == "sys:tool:calc");

        settings = settings with { EnableCalculator = true, EnableCommands = false };
        Assert.Equal("calc:3", Assert.Single(await Find("=1+2")).ItemKey);
        Assert.All(await Find(">settings"), item => Assert.Equal("test.ranked", item.PluginId));
        Assert.Contains(await Find(">cmd"), item => item.PluginId == "test.ranked");
        Assert.DoesNotContain(await Find(">cmd"), item => item.SourceKind == "system");
        Assert.Contains(await Find("cmd"), item => item.ItemKey == "sys:tool:cmd");
        Assert.Contains(await Find("opt"), item => item.ItemKey == "sys:settings");
    }

    [Fact]
    public async Task DisabledFeatures_ExcludeOldHistoryBeforeApplyingRecentLimit()
    {
        DirectoryInfo dir = Directory.CreateTempSubdirectory("SnapFind_DisabledFeatures_");
        try
        {
            await using var history = new FrecencyStore(Path.Combine(dir.FullName, "history.db"));
            await history.RecordLaunchAsync(@"C:\Work\notes.txt", "notes.txt", "", false);
            await history.RecordLaunchAsync("sys:diag", ">diag", "", false, "system");
            await history.RecordLaunchAsync("sys:tool:cmd", "cmd", "", false, "system");
            await history.RecordLaunchAsync("calc:3", "=1+2", "", false, "calc");
            var settings = new AppSettings { EnableCommands = false, EnableCommonTools = false, EnableCalculator = false };
            var search = new SearchOrchestrator(history, null, [], settingsProvider: () => settings) { EmptyQueryRecentLimit = 1 };
            var batches = new List<SearchBatchResult>();
            await search.SearchProgressiveAsync("", batches.Add, CancellationToken.None);
            Assert.Equal(@"C:\Work\notes.txt", Assert.Single(batches[^1].Items).ItemKey);
            Assert.False(search.IsResultEnabled("sys:diag", ">diag"));
            Assert.False(search.IsResultEnabled("sys:tool:cmd", "cmd"));
            Assert.False(search.IsResultEnabled("calc:3", "=1+2"));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public async Task CopiedPaths_ResolveWithoutIndexOrHistory()
    {
        await using var history = new FrecencyStore(":memory:");
        var search = new SearchOrchestrator(history, null, []);
        string folder = Directory.CreateTempSubdirectory("老板 工作台-").FullName;
        string file = Path.Combine(folder, "老板工作台-WorkBuddy安装包.zip");
        try
        {
            File.WriteAllText(file, "");
            foreach (string path in new[] { folder, file, Path.GetPathRoot(folder)! })
            {
                foreach (string query in new[] { path, $" \"{path}\" ", path.Replace('\\', '/') })
                {
                    var batches = new List<SearchBatchResult>();
                    await search.SearchProgressiveAsync(query, batches.Add, CancellationToken.None);
                    await search.SearchFileSystemProgressiveAsync(query, SearchFilter.All, batches.Add, CancellationToken.None);
                    Assert.Equal(2, batches.Count);
                    Assert.All(batches, batch =>
                    {
                        Assert.True(batch.IsFinal);
                        var item = Assert.Single(batch.Items);
                        Assert.Equal(path, item.ItemKey);
                        Assert.Equal(path != file, item.IsDir);
                    });
                }
            }
            var results = new List<SearchBatchResult>();
            await search.SearchFileSystemProgressiveAsync(file, SearchFilter.Folder, results.Add, CancellationToken.None);
            Assert.Equal(folder, Assert.Single(Assert.Single(results).Items).ItemKey);
            Assert.Equal(folder, (await SearchOrchestrator.ResolvePathAsync(folder + "\\", CancellationToken.None))?.ItemKey);
            Assert.Null(await SearchOrchestrator.ResolvePathAsync(file + ".missing", CancellationToken.None));
            SearchOrchestrator.ParseFilterPrefix(@"F:\文件", out string effective, out var filter);
            Assert.Equal(SearchFilter.All, filter);
            Assert.Equal(@"F:\文件", effective);
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(folder);
        }
    }

    private sealed class RankedPlugin(bool triggered) : ISnapFindPlugin
    {
        public PluginMetadata Metadata { get; } = new("test.ranked", "排序测试", new Version(1, 0), triggered ? ["items"] : []);
        public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SearchResultItem>>(
                [new("one", "较低", "", 1), new("ONE", "同项更新", "", 2), new("two", "最高", "", 9999),
                 new("three", "第二", "", 8888)]);
        public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ContextAction>>([]);
        public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResultLimit_AppliesAfterDedupAndSorting_IncludingPluginBatches(bool triggered)
    {
        await using var history = new FrecencyStore(":memory:");
        await using var plugin = new RankedPlugin(triggered);
        var search = new SearchOrchestrator(history, null, [], [plugin]) { LauncherResultLimit = 2 };
        var batches = new List<SearchBatchResult>();
        await search.SearchProgressiveAsync("items test", batches.Add, CancellationToken.None);
        Assert.All(batches, b => Assert.InRange(b.Items.Count, 0, 2));
        Assert.Equal(["two", "three"], batches[^1].Items.Select(item => item.ItemKey));
        search.LauncherResultLimit = 99;
        Assert.Equal(50, search.LauncherResultLimit);
        await search.SearchProgressiveAsync("items test", batches.Add, CancellationToken.None);
        Assert.Equal(3, batches[^1].Items.Count);
        search.LauncherResultLimit = 0;
        Assert.Equal(1, search.LauncherResultLimit);
        await search.SearchProgressiveAsync("items test", batches.Add, CancellationToken.None);
        Assert.Equal("two", Assert.Single(batches[^1].Items).ItemKey);
    }

    private sealed class FaultyPlugin : ISnapFindPlugin
    {
        public int Calls { get; private set; }
        public PluginMetadata Metadata { get; } = new("test.faulty", "Faulty", new Version(1, 0, 0), []);
        public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
        {
            Calls++;
            throw new InvalidOperationException("Boom");
        }
        public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ContextAction>>([]);
        public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task ProgressiveSearch_EmitsBatch1Immediately_AndFusesFrecencyWithBackend()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Orch_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "frecency.db");
        string pipeName = $"SnapFind.Orch.{Guid.NewGuid():N}";

        try
        {
            await using var frecency = new FrecencyStore(dbPath);
            await frecency.InitializeAsync();

            // Record user's favorite README.md in Frecency hot table so it outranks backend hits.
            const string favPath = @"D:\MySecretFav\README.md";
            for (int i = 0; i < 4; i++)
            {
                await frecency.RecordLaunchAsync(favPath, "README.md", @"D:\MySecretFav", false);
            }

            var engine = new MockIndexEngine(simulatedDelay: TimeSpan.FromMilliseconds(45));
            await using var host = new PipeServerHost(pipeName, standalone: true, engine);
            var first = host.CreateListeningInstance();
            using var hostCts = new CancellationTokenSource();
            Task serverTask = host.RunAsync(first, hostCts.Token);

            await using var client = new SnapFindIpcClient(pipeName);
            await client.ConnectAsync(TimeSpan.FromSeconds(3));

            var orchestrator = new SearchOrchestrator(
                frecency,
                client,
                [new CalcPlugin(), new SystemCommandsPlugin()]);

            List<SearchBatchResult> batches = [];
            await orchestrator.SearchProgressiveAsync("readme", b => batches.Add(b), CancellationToken.None);

            Assert.True(batches.Count >= 2);
            Assert.Equal(1, batches[0].BatchNumber);
            Assert.Contains(batches[0].Items, x => x.ItemKey == favPath);

            SearchBatchResult final = batches[^1];
            Assert.Equal(2, final.BatchNumber);
            Assert.True(final.IsFinal);
            // Hot favorite README.md must appear and rank above cold backend README.md!
            Assert.Equal(favPath, final.Items[0].ItemKey);
            Assert.Contains(final.Items, x => x.ItemKey == @"D:\Work\SnapFind\README.md");

            await hostCts.CancelAsync();
            await serverTask;
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ProgressiveSearch_WhenIpcExceeds300msTimeout_KeepsBatch1Gracefully()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_OrchTimeout_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "frecency.db");
        string pipeName = $"SnapFind.OrchTimeout.{Guid.NewGuid():N}";

        try
        {
            await using var frecency = new FrecencyStore(dbPath);
            await frecency.RecordLaunchAsync(@"C:\Hot\notes.txt", "notes.txt", @"C:\Hot", false);

            // Delay > 300ms hard IPC timeout!
            var slowEngine = new MockIndexEngine(simulatedDelay: TimeSpan.FromMilliseconds(600));
            await using var host = new PipeServerHost(pipeName, standalone: true, slowEngine);
            var first = host.CreateListeningInstance();
            using var hostCts = new CancellationTokenSource();
            Task serverTask = host.RunAsync(first, hostCts.Token);

            await using var client = new SnapFindIpcClient(pipeName);
            await client.ConnectAsync(TimeSpan.FromSeconds(3));

            var faulty = new FaultyPlugin();
            var orchestrator = new SearchOrchestrator(
                frecency,
                client,
                [new CalcPlugin()],
                [faulty]);

            List<SearchBatchResult> batches = [];
            await orchestrator.SearchProgressiveAsync("notes", b => batches.Add(b), CancellationToken.None);

            Assert.NotEmpty(batches);
            Assert.Contains(batches[0].Items, x => x.ItemKey == @"C:\Hot\notes.txt");

            // Trip 3-crash circuit breaker on FaultyPlugin.
            await orchestrator.SearchProgressiveAsync("notes", _ => { }, CancellationToken.None);
            await orchestrator.SearchProgressiveAsync("notes", _ => { }, CancellationToken.None);
            await orchestrator.SearchProgressiveAsync("notes", _ => { }, CancellationToken.None);
            Assert.Equal(3, faulty.Calls); // 4th call was circuit-broken!

            await hostCts.CancelAsync();
            await serverTask;
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task EmptyQuery_RecentListIsHiddenByDefault_AndCappedByLimit()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Recent_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            await using var frecency = new FrecencyStore(Path.Combine(tempDir, "frecency.db"));
            await frecency.InitializeAsync();
            await frecency.RecordLaunchAsync(@"C:\Hot\notes.txt", "notes.txt", @"C:\Hot", isDir: false);
            await frecency.RecordLaunchAsync(@"C:\Hot\plan.docx", "plan.docx", @"C:\Hot", isDir: false);
            await frecency.RecordLaunchAsync(@"C:\Hot\Projects", "Projects", @"C:\Hot", isDir: true, kind: "folder");

            var orchestrator = new SearchOrchestrator(frecency, ipcClient: null, [new CalcPlugin(), new SystemCommandsPlugin()]);

            async Task<IReadOnlyList<UnifiedSearchItem>> FinalItemsAsync(string query)
            {
                List<SearchBatchResult> batches = [];
                await orchestrator.SearchProgressiveAsync(query, batches.Add, CancellationToken.None);
                return batches[^1].Items;
            }

            // Default 0: an empty launcher lists nothing, but typed queries still hit the hot table.
            Assert.Equal(0, orchestrator.EmptyQueryRecentLimit);
            Assert.Empty(await FinalItemsAsync(string.Empty));
            Assert.Empty(await FinalItemsAsync("   "));
            Assert.Empty(await FinalItemsAsync("f:"));
            Assert.Contains(await FinalItemsAsync("notes"), i => i.ItemKey == @"C:\Hot\notes.txt");

            orchestrator.EmptyQueryRecentLimit = 2;
            Assert.Equal(2, (await FinalItemsAsync(string.Empty)).Count);

            // The quota is applied after the f:/file: filter, so filtered lists still fill up.
            IReadOnlyList<UnifiedSearchItem> folders = await FinalItemsAsync("f:");
            Assert.Equal(@"C:\Hot\Projects", Assert.Single(folders).ItemKey);
            Assert.Equal(2, (await FinalItemsAsync("file:")).Count);

            orchestrator.EmptyQueryRecentLimit = 999;
            Assert.Equal(SearchOrchestrator.MaxDisplayResults, orchestrator.EmptyQueryRecentLimit);
            Assert.Equal(3, (await FinalItemsAsync(string.Empty)).Count);

            orchestrator.LauncherResultLimit = 1;
            Assert.Single(await FinalItemsAsync(string.Empty));
            Assert.Single(await FinalItemsAsync("file:"));
            Assert.Single(await FinalItemsAsync(">"));
            Assert.Equal("sys:tool:psh", Assert.Single(await FinalItemsAsync("powershell")).ItemKey);
            List<SearchBatchResult> other = [];
            await orchestrator.SearchFileSystemProgressiveAsync(string.Empty, SearchFilter.All, other.Add, CancellationToken.None);
            Assert.Equal(3, other[^1].Items.Count);
            orchestrator.LauncherResultLimit = 50;
            orchestrator.EmptyQueryRecentLimit = 2;
            Assert.Equal(2, (await FinalItemsAsync(string.Empty)).Count);

            orchestrator.EmptyQueryRecentLimit = -5;
            Assert.Equal(0, orchestrator.EmptyQueryRecentLimit);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SearchFileSystemProgressiveAsync_ExcludesPlugins_AndHonorsFolderFilter()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_FsSearch_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "frecency.db");
        string pipeName = $"SnapFind.FsSearch.{Guid.NewGuid():N}";

        try
        {
            await using var frecency = new FrecencyStore(dbPath);
            await frecency.InitializeAsync();
            await frecency.RecordLaunchAsync(@"C:\Users\Demo\Documents", "Documents", @"C:\Users\Demo", isDir: true, kind: "folder");
            await frecency.RecordLaunchAsync(@"C:\Users\Demo\report.pdf", "report.pdf", @"C:\Users\Demo", isDir: false, kind: "file");
            await frecency.RecordLaunchAsync("sys:diag", ">diag", "System", isDir: false, kind: "system");

            var engine = new MockIndexEngine();
            await using var host = new PipeServerHost(pipeName, standalone: true, engine);
            var first = host.CreateListeningInstance();
            using var hostCts = new CancellationTokenSource();
            Task serverTask = host.RunAsync(first, hostCts.Token);

            await using var client = new SnapFindIpcClient(pipeName);
            await client.ConnectAsync(TimeSpan.FromSeconds(3));

            var orchestrator = new SearchOrchestrator(
                frecency,
                client,
                [new CalcPlugin(), new SystemCommandsPlugin()]);

            List<SearchBatchResult> folderOnly = [];
            await orchestrator.SearchFileSystemProgressiveAsync("doc", SearchFilter.Folder, b => folderOnly.Add(b), CancellationToken.None);
            Assert.NotEmpty(folderOnly);
            Assert.All(folderOnly[^1].Items, i => Assert.True(i.IsDir));
            Assert.DoesNotContain(folderOnly[^1].Items, i => i.SourceKind is "system" or "calc");

            List<SearchBatchResult> allFilesAndDirs = [];
            await orchestrator.SearchFileSystemProgressiveAsync("readme", SearchFilter.All, b => allFilesAndDirs.Add(b), CancellationToken.None);
            Assert.NotEmpty(allFilesAndDirs);
            Assert.Contains(allFilesAndDirs[^1].Items, i => !i.IsDir && i.Title.Contains("README", StringComparison.OrdinalIgnoreCase));

            await hostCts.CancelAsync();
            await serverTask;
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
