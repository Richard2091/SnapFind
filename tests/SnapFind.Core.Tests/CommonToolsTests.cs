using SnapFind.Core.Frecency;
using SnapFind.Core.Search;
using SnapFind.Core.Search.Sorting;
using SnapFind.Platform.Win32;
using SnapFind.Plugins.SystemCommands;
using SnapFind.PluginSdk;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class CommonToolsTests
{
    [Theory]
    [InlineData("cmd", "cmd", "cmd.exe", false, null)]
    [InlineData("cmda", "cmda", "cmd.exe", true, null)]
    [InlineData("psh", "psh", @"WindowsPowerShell\v1.0\powershell.exe", false, null)]
    [InlineData("powershell", "psh", @"WindowsPowerShell\v1.0\powershell.exe", false, null)]
    [InlineData("psha", "psha", @"WindowsPowerShell\v1.0\powershell.exe", true, null)]
    [InlineData("powershella", "psha", @"WindowsPowerShell\v1.0\powershell.exe", true, null)]
    [InlineData("hosts", "hosts", "notepad.exe", false, @"drivers\etc\hosts")]
    [InlineData("taskmgr", "taskmgr", "taskmgr.exe", false, null)]
    [InlineData("notepad", "notepad", "notepad.exe", false, null)]
    [InlineData("calc", "calc", "calc.exe", false, null)]
    [InlineData("uninstall", "uninstall", "control.exe", false, "appwiz.cpl")]
    [InlineData("connections", "connections", "control.exe", false, "ncpa.cpl")]
    public async Task Search_ReturnsOnlyFixedRoutes(string alias, string route, string executable, bool admin, string? argument)
    {
        await using var plugin = new SystemCommandsPlugin();
        string query = $"  {alias.ToUpperInvariant()} ";
        var direct = Assert.Single(await plugin.QueryAsync(new SearchQuery(query, query)));
        Assert.Equal("sys:tool:" + route, direct.ItemKey);
        Assert.Equal(admin, direct.Title.Contains("管理员", StringComparison.Ordinal));
        var prefixed = await plugin.QueryAsync(new SearchQuery(">" + query, query));
        Assert.Equal(direct.ItemKey, prefixed.MaxBy(item => item.BaseScore)!.ItemKey);

        const string folder = @"D:\中文 目录 & 项目";
        var info = CommonToolLauncher.CreateStartInfo(direct.ItemKey, folder);
        Assert.NotNull(info);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, executable), info.FileName);
        Assert.Equal(admin, info.Verb == "runas");
        Assert.Equal(CommonToolLauncher.UsesCurrentFolder(direct.ItemKey) ? folder : Environment.SystemDirectory, info.WorkingDirectory);
        Assert.Empty(info.Arguments);
        if (argument is null) Assert.Empty(info.ArgumentList);
        else Assert.Equal(Path.Combine(Environment.SystemDirectory, argument), Assert.Single(info.ArgumentList));
    }

    [Theory]
    [InlineData("cmd extra")]
    [InlineData(">cmd extra")]
    [InlineData("powershell.exe")]
    [InlineData("foo hosts")]
    [InlineData("cm")]
    [InlineData("calc+1")]
    [InlineData(@"C:\cmd")]
    [InlineData("")]
    public async Task MixedQueries_DoNotInvokeCommands(string query)
    {
        await using var plugin = new SystemCommandsPlugin();
        Assert.Empty(await plugin.QueryAsync(new SearchQuery(query, query)));
        Assert.Null(CommonToolLauncher.CreateStartInfo(query));
    }

    [Fact]
    public async Task Toggle_LeavesOriginalCommandsAndFilesAvailable()
    {
        DirectoryInfo dir = Directory.CreateTempSubdirectory("SnapFind_Tools_");
        try
        {
            IReadOnlyList<string> disabled = [];
            await using var plugin = new SystemCommandsPlugin(() => disabled);
            await using var frecency = new FrecencyStore(Path.Combine(dir.FullName, "test.db"));
            await frecency.RecordLaunchAsync(@"C:\Tools\cmd.exe", "cmd.exe", "工具", false, "app");
            var search = new SearchOrchestrator(frecency, null, [plugin],
                sortingProvider: () => new SortingSettings { CategoryPriority = [ResultCategory.Application] });
            async Task<IReadOnlyList<UnifiedSearchItem>> Find(string query)
            {
                List<SearchBatchResult> batches = [];
                await search.SearchProgressiveAsync(query, batches.Add, CancellationToken.None);
                return batches[^1].Items;
            }

            var hits = await Find("cmd");
            Assert.Equal("sys:tool:cmd", hits[0].ItemKey);
            Assert.Equal(@"C:\Tools\cmd.exe", hits[1].ItemKey);
            search.LauncherResultLimit = 1;
            Assert.Equal("sys:tool:cmd", Assert.Single(await Find("cmd")).ItemKey);
            Assert.Equal("sys:tool:cmda", Assert.Single(await Find("cmda")).ItemKey);
            search.LauncherResultLimit = 50;
            Assert.DoesNotContain(await Find("file:cmd"), item => item.SourceKind == "system");
            Assert.Equal("sys:settings", Assert.Single(await Find("opt")).ItemKey);
            Assert.Equal("sys:settings", Assert.Single(await Find(">opt")).ItemKey);
            Assert.Equal(2, (await Find(">pow")).Count);
            disabled = ["cmd", "opt", "psh"];
            Assert.Equal(@"C:\Tools\cmd.exe", Assert.Single(await Find("cmd")).ItemKey);
            Assert.Empty(await Find(">cmd"));
            Assert.Empty(await Find("opt"));
            Assert.Empty(await Find("psh"));
            Assert.Empty(await Find(">powershell"));
            Assert.Equal("sys:tool:cmda", Assert.Single(await Find("cmda")).ItemKey);
            Assert.Equal("sys:tool:psha", Assert.Single(await Find("powershella")).ItemKey);
            disabled = SnapFind.Core.Plugins.CommonToolRegistry.BuiltIns.Select(tool => tool.Id).ToArray();
            Assert.Equal(4, (await Find(">")).Count);
            Assert.Equal("sys:settings", Assert.Single(await Find(">settings")).ItemKey);
        }
        finally { dir.Delete(recursive: true); }
    }
}
