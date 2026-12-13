using SnapFind.Engine;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class MockIndexEngineTests
{
    [Fact]
    public async Task SearchAsync_MatchesChinesePinyinAndFolderFilter()
    {
        var engine = new MockIndexEngine();

        SearchResponse res = await engine.SearchAsync(new SearchRequest("dy", Filter: SearchFilter.Folder));

        Assert.Single(res.Items);
        Assert.Equal("电影素材_2026", res.Items[0].Name);
        Assert.True(res.Items[0].IsDir);
    }

    [Fact]
    public async Task SearchAsync_WhenCanceled_SetsCanceledFlagAndThrows()
    {
        var engine = new MockIndexEngine(TimeSpan.FromSeconds(2));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(40));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => engine.SearchAsync(new SearchRequest("readme"), cts.Token));

        Assert.True(engine.LastSearchWasCanceled);
    }
}
