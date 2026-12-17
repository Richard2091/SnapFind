using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class FuzzyNameTests
{
    [Theory]
    [InlineData("wxcs", false)]
    [InlineData("weixince", false)]
    [InlineData("wx cs", true)]
    [InlineData("微 测", true)]
    [InlineData("微测", false)]
    [InlineData("信-测", true)]
    public void PinyinAndLiteralRespectBoundaries(string query, bool matches)
    {
        using var index = VolumeIndex.BuildInitial("D:", Guid.NewGuid(), 5, 1, 0,
            [new(10, 5, "微信-测试.doc", 0, 0)]);
        var result = index.Search(QueryParser.Parse(query), 10, SearchFilter.All, null, CancellationToken.None);
        Assert.Equal(matches, result.Items.Count > 0);
    }

    [Theory]
    [InlineData("project boss release", "boss-station-release")]
    [InlineData("boss sta relea 安装包", "老板工作台-WorkBuddy安装包.zip")]
    [InlineData("安装包 relea boss sta", "老板工作台-WorkBuddy安装包.zip")]
    [InlineData("pjs bss rls", "boss-station-release")]
    [InlineData("bosssta安装包", null)]
    [InlineData("bsstn", null)]
    [InlineData("bss stn", "boss-station-release")]
    [InlineData("老台 wrk bdy 安包", "老板工作台-WorkBuddy安装包.zip")]
    [InlineData("老台WB安", null)]
    [InlineData("wkbdy", null)]
    [InlineData("boss安装包", null)]
    [InlineData("boss-st", "boss-station-release")]
    [InlineData("\"boss 安装包\"", null)]
    [InlineData("boss 缺失 安装包", null)]
    [InlineData("boss", "boss-station-release")]
    public void SeparateKeywords_RequireEveryTermAndAtLeastOneNameHit(string query, string? expected)
    {
        using var index = VolumeIndex.BuildInitial("D:", Guid.NewGuid(), 5, 1, 0,
        [
            new(10, 5, "Projects", NtfsConstants.FileAttributeDirectory, 0),
            new(11, 10, "boss-station-release", NtfsConstants.FileAttributeDirectory, 0),
            new(12, 11, "老板工作台-WorkBuddy安装包.zip", 0, 0),
            new(13, 11, "notes.txt", 0, 0),
            new(14, 5, "安装包.zip", 0, 0)
        ]);
        var result = index.Search(QueryParser.Parse(query), 10, SearchFilter.All, null, CancellationToken.None);
        if (expected == null) Assert.Empty(result.Items);
        else Assert.Equal(expected, Assert.Single(result.Items).Name);
    }

    [Theory]
    [InlineData(@"cts\boss-st", "boss-station-release")]
    [InlineData(@"tion-release\老板工作台-Wor", "老板工作台-WorkBuddy安装包.zip")]
    [InlineData("pjs/BST", null)]
    [InlineData(@"bsrl\老台WB安", null)]
    [InlineData(@"d:\cts\boss-st", "boss-station-release")]
    [InlineData(@"cts\boss-st\", "老板工作台-WorkBuddy安装包.zip")]
    [InlineData(@"cts\boss-st .zip", "老板工作台-WorkBuddy安装包.zip")]
    [InlineData(@"c:\cts\boss-st", null)]
    [InlineData(@"cts\台老板", null)]
    public void PathFragments_MatchTargetBeforeContents(string query, string? expected)
    {
        using var index = VolumeIndex.BuildInitial("D:", Guid.NewGuid(), 5, 1, 0,
        [
            new(10, 5, "Projects", NtfsConstants.FileAttributeDirectory, 0),
            new(11, 10, "boss-station-release", NtfsConstants.FileAttributeDirectory, 0),
            new(12, 11, "老板工作台-WorkBuddy安装包.zip", 0, 0),
            new(13, 5, "boss-station-release", NtfsConstants.FileAttributeDirectory, 0)
        ]);
        var parsed = QueryParser.Parse(query);
        var result = index.Search(parsed, 10, SearchFilter.All, null, CancellationToken.None);
        Assert.Equal(expected, result.Items.Count == 0 ? null : result.Items[0].Name);
        if (expected != null && parsed.MatchLeaf) Assert.NotEmpty(result.Items[0].MatchRanges);
        if (expected == "boss-station-release") Assert.Equal(@"D:\Projects", result.Items[0].ParentPath.TrimEnd('\\'));
    }

    [Theory]
    [InlineData("pw", 0, 2)]
    [InlineData("sHl", 5, 8)]
    [InlineData("OW", 1, 2)]
    [InlineData("w", 2, 2)]
    public void FolderAndFileHits_HighlightOrderedCharacters(string query, int start, int last)
    {
        using var index = VolumeIndex.BuildInitial("D:", Guid.NewGuid(), 5, 1, 0,
        [
            new(10, 5, "PowerShell", NtfsConstants.FileAttributeDirectory, 0),
            new(11, 10, "PowerShell.txt", 0, 0)
        ]);
        var result = index.Search(QueryParser.Parse(query), 20, SearchFilter.All, null, CancellationToken.None);
        Assert.Equal(2, result.Items.Count);
        Assert.All(result.Items, item =>
        {
            Assert.Equal(start, item.MatchRanges[0][0]);
            Assert.Equal(last + 1, item.MatchRanges[^1][1]);
            Assert.Equal(query.ToLowerInvariant(), string.Concat(item.MatchRanges.Select(r => item.Name[r[0]..r[1]])).ToLowerInvariant());
        });
    }

    [Fact]
    public void NonAscii_CaseInsensitiveExactStemOutranksPartialMatches()
    {
        using var index = VolumeIndex.BuildInitial("C:", Guid.NewGuid(), 5, 1, 0,
        [
            new(10, 5, "Äpfel.txt", 0, 0),
            new(11, 5, "äpfelbaum.txt", 0, 0),
            new(12, 5, "Ä-pfel.txt", 0, 0)
        ]);
        var result = index.Search(QueryParser.Parse("äPFEL"), 10, SearchFilter.File, null, CancellationToken.None);
        Assert.Equal(["Äpfel.txt", "äpfelbaum.txt"], result.Items.Select(item => item.Name));
    }

    [Fact]
    public void NonAscii_FuzzyMatchesRespectCharacterBoundariesAndFilters()
    {
        using var index = VolumeIndex.BuildInitial("C:", Guid.NewGuid(), 5, 1, 0,
        [
            new(10, 5, "项目清单.doc", 0, 0),
            new(11, 5, "项目清单.txt", 0, 0),
            new(12, 5, "单独项目.doc", 0, 0)
        ]);
        var result = index.Search(QueryParser.Parse("项单 .doc"), 10, SearchFilter.File, null, CancellationToken.None);
        Assert.Equal("项目清单.doc", Assert.Single(result.Items).Name);
        Assert.False(FuzzyMatch.IsMatch("PowerShell", "wp"));
        Assert.False(FuzzyMatch.IsMatch("PowerShell", "www"));
        Assert.Equal([[3, 5]], FuzzyMatch.Find("P_pPW", "pw"));
    }
}
