using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class VolumeExclusionTests
{
    private const ulong Root = 5;
    private const uint DirectoryFlag = NtfsConstants.FileAttributeDirectory;
    private const uint Rename = NtfsConstants.UsnReasonRenameNewName;

    private static VolumeIndex Build(RawUsnRecord[] records, params FileRule[] exclusions)
        => VolumeIndex.BuildInitial("D:", Guid.NewGuid(), Root, 42, 10, records, exclusions: exclusions);

    private static SearchResponse Find(VolumeIndex index, string term, string? scope = null)
        => index.Search(QueryParser.Parse(term), 50, SearchFilter.All, scope, CancellationToken.None);

    [Fact]
    public void InitialScan_ResolvesOutOfOrderParents_AndMatchesWholeSegmentsOrNames()
    {
        using var index = Build(
        [
            new(11, 10, "data.txt", 0, 0),
            new(10, 9, "Ärger", DirectoryFlag, 0),
            new(9, Root, "资料", DirectoryFlag, 0),
            new(12, 9, "Ärger2", DirectoryFlag, 0),
            new(13, 12, "data.txt", 0, 0),
            new(14, 12, "data.TMP", 0, 0),
            new(15, 12, "Cache", DirectoryFlag, 0),
            new(16, 15, "data.txt", 0, 0),
            new(17, Root, "$Recycle.Bin", DirectoryFlag, 0),
            new(18, 17, "data.txt", 0, 0)
        ], new FileRule(@"d:\资料\ärger"), new FileRule(@"C:\资料"), new FileRule(@"^cache$|\.tmp$", true));

        Assert.Equal(3, index.ActiveCount);
        SearchResponse hits = Find(index, "data");
        Assert.Equal(1, hits.TotalMatched);
        Assert.Equal(@"D:\资料\Ärger2", Assert.Single(hits.Items).ParentPath);
        Assert.Empty(Find(index, "data", @"D:\资料\Ärger").Items);
        Assert.Empty(Find(index, "cache").Items);

        index.SetExclusions([new FileRule(@"D:\")]);
        Assert.Equal(0, index.ActiveCount);
        Assert.Empty(Find(index, "data").Items);
        index.SetExclusions([]);
        Assert.Equal(8, index.ActiveCount);
        Assert.Equal(4, Find(index, "data").TotalMatched);
    }

    [Fact]
    public void Usn_RenamingAPathPrefixOrMovingAcrossExclusions_ReevaluatesNestedRules()
    {
        using var index = Build(
        [
            new(10, Root, "Temp", DirectoryFlag, 0),
            new(11, 10, "Private", DirectoryFlag, 0),
            new(12, 11, "sample.txt", 0, 0),
            new(13, 11, "sample.tmp", 0, 0),
            new(14, Root, "Cache", DirectoryFlag, 0)
        ], new FileRule(@"D:\Work\Private"), new FileRule(@"^cache$|\.tmp$", true));

        Assert.Equal(3, index.ActiveCount);
        index.ApplyUsnBatch([new(10, Root, "Work", DirectoryFlag, Rename)], 11);
        Assert.Equal(1, index.ActiveCount);
        Assert.Empty(Find(index, "sample").Items);
        index.ApplyUsnBatch([new(10, 14, "Work", DirectoryFlag, Rename)], 12);
        Assert.Equal(0, index.ActiveCount);
        index.ApplyUsnBatch([new(10, Root, "Temp", DirectoryFlag, Rename)], 13);
        Assert.Equal(3, index.ActiveCount);
        Assert.Equal("sample.txt", Assert.Single(Find(index, "sample").Items).Name);

        index.ApplyUsnBatch([new(13, 11, "sample.log", 0, Rename)], 14);
        Assert.Equal(4, index.ActiveCount);
        index.ApplyUsnBatch([new(13, 14, "sample.log", 0, Rename)], 15);
        Assert.Equal(3, index.ActiveCount);
        index.ApplyUsnBatch([new(14, Root, "Public", DirectoryFlag, Rename)], 16);
        Assert.Equal(5, index.ActiveCount);
        Assert.Equal(2, Find(index, "sample").TotalMatched);
    }

    [Fact]
    public void Usn_CreationDeletionReplayAndCompaction_KeepVisibilityAndCountsConsistent()
    {
        using var index = Build(
        [
            new(10, Root, "discard.txt", 0, 0),
            new(11, Root, "Work", DirectoryFlag, 0)
        ], new FileRule(@"D:\Work\Logs"));

        RawUsnRecord[] batch =
        [
            new(12, 13, "entry.txt", 0, NtfsConstants.UsnReasonFileCreate),
            new(13, 11, "Logs", DirectoryFlag, NtfsConstants.UsnReasonFileCreate),
            new(14, 13, "entry2.txt", 0, NtfsConstants.UsnReasonFileCreate)
        ];
        index.ApplyUsnBatch(batch, 11);
        Assert.Equal(2, index.ActiveCount);
        Assert.Empty(Find(index, "entry").Items);
        index.ApplyUsnBatch(batch, 11);
        Assert.Equal(2, index.ActiveCount);
        index.ApplyUsnBatch(
        [
            new(10, Root, "discard.txt", 0, NtfsConstants.UsnReasonFileDelete),
            new(12, 13, "entry.txt", 0, NtfsConstants.UsnReasonFileDelete)
        ], 12);
        Assert.Equal(1, index.ActiveCount);
        Assert.True(index.CompactIfNeeded());
        Assert.Equal(1, index.ActiveCount);
        index.ApplyUsnBatch([new(13, 11, "Visible", DirectoryFlag, Rename)], 13);
        Assert.Equal(3, index.ActiveCount);
        Assert.Equal(@"D:\Work\Visible", Assert.Single(Find(index, "entry").Items).ParentPath);
    }

    [Fact]
    public void DelayedParent_StaysHiddenAcrossBatchesCompactionAndSnapshotUntilItsPathIsKnown()
    {
        string cache = Path.Combine(Path.GetTempPath(), $"SnapFind_Parents_{Guid.NewGuid():N}");
        try
        {
            var store = new BinarySnapshotStore(cache);
            using var index = Build([new(30, 20, "from-scan.txt", 0, 0)]);
            Assert.Equal(0, index.ActiveCount);
            index.ApplyUsnBatch(
            [
                new(31, 20, "from-usn.txt", 0, NtfsConstants.UsnReasonFileCreate),
                new(32, 20, "deleted.txt", 0, NtfsConstants.UsnReasonFileCreate),
                new(33, 21, "moved.txt", 0, NtfsConstants.UsnReasonFileCreate)
            ], 11);
            Assert.Empty(Find(index, "txt").Items);

            index.ApplyUsnBatch(
            [
                new(32, 20, "deleted.txt", 0, NtfsConstants.UsnReasonFileDelete),
                new(33, Root, "moved.txt", 0, Rename)
            ], 12);
            Assert.True(index.CompactIfNeeded(thresholdRatio: 0.1));
            Assert.Equal(1, index.ActiveCount);
            store.Save(index);

            using VolumeIndex? loaded = store.TryLoad("D:", index.VolumeGuid, 42);
            Assert.NotNull(loaded);
            Assert.Equal("moved.txt", Assert.Single(Find(loaded, "txt").Items).Name);
            loaded.SetExclusions([new FileRule(@"D:\Work\Secret")]);
            loaded.ApplyUsnBatch([new(20, 10, "Secret", DirectoryFlag, NtfsConstants.UsnReasonFileCreate)], 13);
            Assert.Equal(1, loaded.ActiveCount);
            loaded.ApplyUsnBatch([new(10, Root, "Work", DirectoryFlag, NtfsConstants.UsnReasonFileCreate)], 14);
            Assert.Equal(2, loaded.ActiveCount);
            Assert.Empty(Find(loaded, "from").Items);

            loaded.SetExclusions([]);
            Assert.Equal(5, loaded.ActiveCount);
            SearchResponse restored = Find(loaded, "from");
            Assert.Equal(2, restored.TotalMatched);
            Assert.All(restored.Items, hit => Assert.Equal(@"D:\Work\Secret", hit.ParentPath));
            Assert.Empty(Find(loaded, "deleted").Items);
        }
        finally
        {
            if (Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
        }
    }

    [Fact]
    public void Snapshot_RecomputesSavedFlagsBeforeApplyingCurrentRules()
    {
        string cache = Path.Combine(Path.GetTempPath(), $"SnapFind_Rules_{Guid.NewGuid():N}");
        try
        {
            var store = new BinarySnapshotStore(cache);
            using var original = Build(
            [
                new(10, Root, "Logs", DirectoryFlag, 0),
                new(11, 10, "before.txt", 0, 0),
                new(12, Root, "after.txt", 0, 0),
                new(13, Root, "$Extend", DirectoryFlag, 0)
            ], new FileRule(@"D:\Logs"), new FileRule("^after", true));
            Assert.Equal(0, original.ActiveCount);
            store.Save(original);

            using VolumeIndex? loaded = store.TryLoad("D:", original.VolumeGuid, 42);
            Assert.NotNull(loaded);
            Assert.Equal(3, loaded.ActiveCount);
            loaded.SetExclusions([new FileRule("^before", true)]);
            Assert.Equal(2, loaded.ActiveCount);
            Assert.Equal("after.txt", Assert.Single(Find(loaded, "txt").Items).Name);
            loaded.ApplyUsnBatch([new(11, 10, "edited.txt", 0, Rename)], 11);
            Assert.Equal(3, loaded.ActiveCount);
        }
        finally
        {
            if (Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
        }
    }

    [Fact]
    public void HiddenOrSystem_IsReportedWithoutAnUnconditionalScorePenalty()
    {
        using var index = Build(
        [
            new(10, Root, "A", DirectoryFlag, 0),
            new(11, Root, "B", DirectoryFlag, 0),
            new(12, Root, "C", DirectoryFlag, 0),
            new(13, 10, "example.txt", 0, 0),
            new(14, 11, "example.txt", NtfsConstants.FileAttributeHidden, 0),
            new(15, 12, "example.txt", NtfsConstants.FileAttributeSystem, 0)
        ]);

        SearchResponse response = Find(index, "example");
        Assert.Equal(3, response.TotalMatched);
        Assert.Equal(2, response.Items.Count(item => item.IsHiddenOrSystem));
        Assert.Single(response.Items.Select(item => item.BaseScore).Distinct());
    }
}
