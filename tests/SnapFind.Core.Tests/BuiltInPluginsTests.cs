using SnapFind.Plugins.Calc;
using SnapFind.Plugins.SystemCommands;
using SnapFind.PluginSdk;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class BuiltInPluginsTests
{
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

    [Fact]
    public async Task SystemCommandsPlugin_MatchesDiagReindexSettingsAndQuit()
    {
        var sys = new SystemCommandsPlugin();
        IReadOnlyList<SearchResultItem> all = await sys.QueryAsync(new SearchQuery(">", ">"));
        Assert.Equal(4, all.Count);
        Assert.Contains(all, item => item.ItemKey == "sys:settings");

        IReadOnlyList<SearchResultItem> diag = await sys.QueryAsync(new SearchQuery(">diag", ">diag"));
        Assert.Single(diag);
        Assert.Equal("sys:diag", diag[0].ItemKey);
    }
}
