using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class AdvancedSearchTests
{
    [Fact]
    public void EmptyName_CombinesScopeExtensionsAndUserExclusionsBeforeCap()
    {
        RawUsnRecord[] records =
        [
            new(10, 5, "Work", NtfsConstants.FileAttributeDirectory, 0),
            new(11, 5, "Work2", NtfsConstants.FileAttributeDirectory, 0),
            new(12, 10, "Sub", NtfsConstants.FileAttributeDirectory, 0),
            new(13, 10, "Private", NtfsConstants.FileAttributeDirectory, 0),
            new(14, 11, "Other.pdf", 0, 0),
            new(15, 13, "Private.pdf", 0, 0),
            new(16, 10, "Readme.txt", 0, 0),
            new(17, 12, "合同.PDF", 0, 0)
        ];
        using var index = VolumeIndex.BuildInitial("D:", Guid.NewGuid(), 5, 1, 0, records);
        var request = new SearchRequest("", @"D:\Work\", 1, Advanced: new() { Extensions = [".docx", ".pdf"] })
        {
            ExcludeParent = parent => parent == @"D:\Work\Private"
        };
        var result = index.SearchAdvanced(QueryParser.Parse(""), request, default);
        Assert.Equal("合同.PDF", Assert.Single(result.Items).Name);
        Assert.Equal(1, result.TotalMatched);
        Assert.Empty(index.SearchAdvanced(QueryParser.Parse("合同 .docx"), request, default).Items);
        Assert.Throws<OperationCanceledException>(() =>
            index.SearchAdvanced(QueryParser.Parse(""), request, new CancellationToken(true)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    public void MetadataUsesRealFileSizesAndHalfOpenUtcTimes(int distractors)
    {
        if (!OperatingSystem.IsWindows()) return;
        string folder = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var records = new List<RawUsnRecord>();
            ulong id = 5;
            foreach (string segment in folder[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                records.Add(new(id + 1, id, segment, NtfsConstants.FileAttributeDirectory, 0));
                id++;
            }
            ulong parent = id;
            for (int i = 0; i < distractors; i++)
            {
                string name = $"合同{i}.pdf";
                records.Add(new(++id, parent, name, 0, 0));
                File.WriteAllBytes(Path.Combine(folder, name), [1]);
            }
            string target = Path.Combine(folder, "合同.pdf");
            File.WriteAllBytes(target, [1, 2, 3]);
            records.Add(new(++id, parent, "合同.pdf", 0, 0));
            long ticks = File.GetLastWriteTimeUtc(target).Ticks;
            using var index = VolumeIndex.BuildInitial(folder[..2], Guid.NewGuid(), 5, 1, 0, records);
            var filter = new AdvancedSearchFilter
            {
                Extensions = [".pdf"], MinBytes = 3, MaxBytes = 3,
                ModifiedFromUtcTicks = ticks, ModifiedBeforeUtcTicks = ticks + 1
            };
            SearchResponse Find(string query, AdvancedSearchFilter criteria) => index.SearchAdvanced(
                QueryParser.Parse(query), new SearchRequest(query, folder, 1, Advanced: criteria), default);
            Assert.Equal("合同.pdf", Assert.Single(Find("", filter).Items).Name);
            Assert.Equal("合同.pdf", Assert.Single(Find("合同", filter).Items).Name);
            Assert.Empty(Find("", filter with { ModifiedBeforeUtcTicks = ticks }).Items);
            Assert.Empty(Find("", filter with { ModifiedFromUtcTicks = ticks + 1 }).Items);
            Assert.Empty(Find("", filter with { MinBytes = 2, MaxBytes = 2 }).Items);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
