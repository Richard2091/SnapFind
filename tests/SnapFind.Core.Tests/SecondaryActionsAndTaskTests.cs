using SnapFind.Core.Frecency;
using SnapFind.Core.Ipc;
using SnapFind.Core.Search;
using SnapFind.Core.Service;
using SnapFind.Engine;
using SnapFind.Plugins.Calc;
using SnapFind.Plugins.SystemCommands;
using SnapFind.Protocol;
using SnapFind.Service;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class SecondaryActionsAndTaskTests
{
    [Theory]
    [InlineData("folder:docs", "docs", SearchFilter.Folder)]
    [InlineData("f:  projects", "projects", SearchFilter.Folder)]
    [InlineData("FOLDER:Downloads", "Downloads", SearchFilter.Folder)]
    [InlineData("file:readme", "readme", SearchFilter.File)]
    [InlineData("FILE: app.json", "app.json", SearchFilter.File)]
    [InlineData("readme.md", "readme.md", SearchFilter.All)]
    [InlineData("folder:", "", SearchFilter.Folder)]
    public void ParseFilterPrefix_ParsesFolderFileAndAllPrefixes(string input, string expectedQuery, SearchFilter expectedFilter)
    {
        SearchOrchestrator.ParseFilterPrefix(input, out string effectiveQuery, out SearchFilter filter);
        Assert.Equal(expectedQuery, effectiveQuery);
        Assert.Equal(expectedFilter, filter);
    }

    [Fact]
    public void BuildActionsForItem_BuildsExpectedActionsPerKind()
    {
        IReadOnlyList<LauncherActionItem> fileActions = LauncherActionModel.BuildActionsForItem(
            @"C:\Tools\app.exe",
            isDir: false,
            sourceKind: "file");
        Assert.Contains(fileActions, a => a.ActionId == "open" && a.IsDefault);
        Assert.Contains(fileActions, a => a.ActionId == "reveal");
        Assert.Contains(fileActions, a => a.ActionId == "copy_path");
        Assert.Contains(fileActions, a => a.ActionId == "open_terminal");
        Assert.Contains(fileActions, a => a.ActionId == "run_as_admin");
        Assert.Contains(fileActions, a => a.ActionId == "properties");
        Assert.DoesNotContain(fileActions, a => a.ActionId == "toggle_favorite");

        IReadOnlyList<LauncherActionItem> dirActions = LauncherActionModel.BuildActionsForItem(
            @"D:\Projects",
            isDir: true,
            sourceKind: "folder",
            isFavoriteFolder: false);
        Assert.Contains(dirActions, a => a.ActionId == "toggle_favorite" && a.Title == "添加到收藏目录");
        Assert.DoesNotContain(dirActions, a => a.ActionId == "run_as_admin");

        IReadOnlyList<LauncherActionItem> favDirActions = LauncherActionModel.BuildActionsForItem(
            @"D:\Projects",
            isDir: true,
            sourceKind: "folder",
            isFavoriteFolder: true);
        Assert.Contains(favDirActions, a => a.ActionId == "toggle_favorite" && a.Title == "移出收藏目录");

        IReadOnlyList<LauncherActionItem> calcActions = LauncherActionModel.BuildActionsForItem(
            "calc:42",
            isDir: false,
            sourceKind: "calc");
        Assert.Single(calcActions);
        Assert.Equal("open", calcActions[0].ActionId);
    }

    [Fact]
    public void BuildCreateTaskArguments_HandlesPathsWithSpaces()
    {
        string args = ElevatedTaskManager.BuildCreateTaskArguments(@"C:\Program Files\SnapFind\SnapFind.Service.exe");
        Assert.Contains("/TN \"SnapFind.IndexService\"", args, StringComparison.Ordinal);
        Assert.Contains("\\\"C:\\Program Files\\SnapFind\\SnapFind.Service.exe\\\" --standalone --pipe SnapFind.Ipc.v1", args, StringComparison.Ordinal);
        Assert.Contains("/SC ONLOGON", args, StringComparison.Ordinal);
        Assert.Contains("/RL HIGHEST", args, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SearchProgressiveAsync_WithFolderPrefix_FiltersOutCalcAndFiles()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Filter_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "frecency.db");
        string pipeName = $"SnapFind.Filter.{Guid.NewGuid():N}";

        try
        {
            await using var frecency = new FrecencyStore(dbPath);
            await frecency.InitializeAsync();
            await frecency.RecordLaunchAsync(@"C:\Work\AlphaFile.txt", "AlphaFile.txt", @"C:\Work", isDir: false);
            await frecency.RecordLaunchAsync(@"C:\Work\AlphaDir", "AlphaDir", @"C:\Work", isDir: true);

            var engine = new MockIndexEngine(simulatedDelay: TimeSpan.FromMilliseconds(15));
            await using var host = new PipeServerHost(pipeName, standalone: true, engine);
            var first = host.CreateListeningInstance();
            using var hostCts = new CancellationTokenSource();
            Task serverTask = host.RunAsync(first, hostCts.Token);

            await using var client = new SnapFindIpcClient(pipeName);
            await client.ConnectAsync(TimeSpan.FromSeconds(3));

            var orchestrator = new SearchOrchestrator(frecency, client, [new CalcPlugin(), new SystemCommandsPlugin()]);
            var batches = new List<SearchBatchResult>();

            await orchestrator.SearchProgressiveAsync(
                "f:Alpha",
                b => batches.Add(b),
                CancellationToken.None);

            Assert.NotEmpty(batches);
            SearchBatchResult finalBatch = batches[^1];
            Assert.NotEmpty(finalBatch.Items);
            Assert.All(finalBatch.Items, item => Assert.True(item.IsDir));
            Assert.DoesNotContain(finalBatch.Items, item => item.ItemKey.EndsWith("AlphaFile.txt", StringComparison.OrdinalIgnoreCase));

            hostCts.Cancel();
            await serverTask;
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { /* ignore */ }
        }
    }
}
