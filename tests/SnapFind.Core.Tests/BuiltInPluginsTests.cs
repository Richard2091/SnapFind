using SnapFind.Plugins.Apps;
using SnapFind.Plugins.Calc;
using SnapFind.Plugins.SystemCommands;
using SnapFind.PluginSdk;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class BuiltInPluginsTests
{
    [Theory]
    [InlineData("gpt")]
    [InlineData("ht p")]
    [InlineData("C gt")]
    [InlineData("a")]
    public async Task PackagedApplications_MatchFragmentsAndKeepShellLaunchKey(string query)
    {
        const string key = @"shell:AppsFolder\Contoso.Test_abcd012345678!App";
        Assert.True(AppsPlugin.IsPackagedApp(key));
        Assert.False(AppsPlugin.IsPackagedApp(@"shell:AppsFolder\C:\tools\Test_!App.exe"));
        await using var apps = new AppsPlugin();
        apps.SetAppsForTesting([("ChatGPT", key)]);
        var result = Assert.Single(await apps.QueryAsync(new SearchQuery(query, query)));
        Assert.Equal(key, result.ItemKey);
        Assert.Equal("app", result.IconKey);
        Assert.Equal("Windows 应用", result.Subtitle);
    }

    [Theory]
    [InlineData("ChatGPT", "htp", false)]
    [InlineData("ChatGPT", "Cgt", false)]
    [InlineData("ChatGPT", "atGP", true)]
    [InlineData("Visual Studio Code", "vsc", false)]
    [InlineData("Visual Studio Code", "vsl std cd", true)]
    [InlineData("boss-station", "bsstn", false)]
    [InlineData("boss-station", "bss stn", true)]
    [InlineData("微信WorkBuddy", "wxwork", false)]
    [InlineData("微信WorkBuddy", "wx wrk bd", true)]
    [InlineData("微信-测试版", "wxcs", false)]
    [InlineData("微信-测试版", "wx cs", true)]
    public async Task AppAbbreviations_RespectWordBoundaries(string name, string query, bool expected)
    {
        await using var apps = new AppsPlugin();
        apps.SetAppsForTesting([(name, @"C:\Start Menu\demo.lnk")]);
        var hits = await apps.QueryAsync(new SearchQuery(query, query));
        Assert.Equal(expected, hits.Count == 1);
    }

    [Theory]
    [InlineData(">dg", "sys:diag")]
    [InlineData(">复 报", "sys:diag")]
    [InlineData("脚终 管理", "sys:tool:psha")]
    [InlineData("脚终管理", null)]
    public async Task CommandsAndTools_RespectWordBoundaries(string query, string? expected)
    {
        await using var sys = new SystemCommandsPlugin();
        var hits = await sys.QueryAsync(new SearchQuery(query, query));
        if (expected is null) Assert.Empty(hits);
        else Assert.Equal(expected, Assert.Single(hits).ItemKey);
    }

    [Theory]
    [InlineData("=24*365", "8760")]
    [InlineData("=(10 + 5) * 2 - 3^2", "21")]
    [InlineData("= -5 + 12.5", "7.5")]
    public async Task CalcPlugin_EvaluatesValidExpressions(string query, string expected)
    {
        var calc = new CalcPlugin();
        IReadOnlyList<SearchResultItem> items = await calc.QueryAsync(new SearchQuery(query, query));
        Assert.Single(items);
        Assert.Equal(expected, items[0].Title);
    }

    [Theory]
    [InlineData("=10/0")]
    [InlineData("=abc+1")]
    [InlineData("24*365")]
    public async Task CalcPlugin_IgnoresInvalidOrNonPrefixedInput(string query)
    {
        var calc = new CalcPlugin();
        IReadOnlyList<SearchResultItem> items = await calc.QueryAsync(new SearchQuery(query, query));
        Assert.Empty(items);
    }

    [Theory]
    [InlineData("weixin")]
    [InlineData("wx")]
    [InlineData("微信")]
    public async Task AppsPlugin_MatchesChineseAppNameByPinyin(string query)
    {
        var apps = new AppsPlugin();
        apps.SetAppsForTesting(
        [
            ("微信", @"C:\Start Menu\微信\微信.lnk"),
            ("企业微信", @"C:\Start Menu\企业微信.lnk"),
            ("Visual Studio Code", @"C:\Start Menu\Visual Studio Code.lnk"),
        ]);

        IReadOnlyList<SearchResultItem> items = await apps.QueryAsync(new SearchQuery(query, query));

        Assert.Equal(2, items.Count);
        Assert.Equal("微信", items[0].Title);
        Assert.Equal("企业微信", items[1].Title);
    }

    [Fact]
    public async Task AppsPlugin_PinyinDoesNotOutrankLiteralPrefix()
    {
        var apps = new AppsPlugin();
        apps.SetAppsForTesting(
        [
            ("网易云音乐", @"C:\Start Menu\网易云音乐.lnk"),
            ("WPS Office", @"C:\Start Menu\WPS Office.lnk"),
        ]);

        IReadOnlyList<SearchResultItem> items = await apps.QueryAsync(new SearchQuery("wps", "wps"));

        Assert.Single(items);
        Assert.Equal("WPS Office", items[0].Title);

        items = await apps.QueryAsync(new SearchQuery("w", "w"));
        Assert.Equal("WPS Office", items[0].Title);
        Assert.Equal("网易云音乐", items[1].Title);
    }

    [Fact]
    public async Task SystemCommandsPlugin_MatchesDiagReindexSettingsAndQuit()
    {
        var sys = new SystemCommandsPlugin();
        IReadOnlyList<SearchResultItem> all = await sys.QueryAsync(new SearchQuery(">", ">"));
        Assert.Equal(14, all.Count);
        Assert.Contains(all, item => item.ItemKey == "sys:settings");

        IReadOnlyList<SearchResultItem> diag = await sys.QueryAsync(new SearchQuery(">diag", ">diag"));
        Assert.Single(diag);
        Assert.Equal("sys:diag", diag[0].ItemKey);
    }
}
