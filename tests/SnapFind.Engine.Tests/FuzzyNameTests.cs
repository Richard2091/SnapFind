using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class FuzzyNameTests
{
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
        Assert.Equal(["Äpfel.txt", "äpfelbaum.txt", "Ä-pfel.txt"], result.Items.Select(item => item.Name));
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
