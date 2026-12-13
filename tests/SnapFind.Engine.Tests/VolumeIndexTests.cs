using System.Runtime.CompilerServices;
using System.Text;
using SnapFind.Engine.Pinyin;
using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class VolumeIndexTests
{
    [Fact]
    public void FileNodeLayout_Is24BytesAndZeroManagedReferences()
    {
        Assert.Equal(24, Unsafe.SizeOf<FileNode>());
        Assert.False(RuntimeHelpers.IsReferenceOrContainsReferences<FileNode>());
    }

    [Fact]
    public void Utf8NameArena_CrossSlabBoundary_StaysContiguous()
    {
        var arena = new Utf8NameArena();
        byte[] chunk = new byte[60000];
        Array.Fill(chunk, (byte)'a');

        int lastOffset = 0;
        ushort lastLen = 0;
        // Fill > 4 MB to force slab rollover.
        for (int i = 0; i < 75; i++)
        {
            lastOffset = arena.Append(chunk, out lastLen);
        }

        Assert.Equal(60000, lastLen);
        ReadOnlySpan<byte> readBack = arena.GetSpan(lastOffset, lastLen);
        Assert.Equal(60000, readBack.Length);
        Assert.True(readBack.SequenceEqual(chunk));
        Assert.Equal(2 * Utf8NameArena.SlabSize, arena.AllocatedBytes);
    }

    [Fact]
    public void FrnMap_InsertLookupUpdateAndBackwardShiftDelete()
    {
        var map = new FrnMap(16);
        for (ulong i = 1; i <= 200; i++)
        {
            map.Set(i * 100003UL, (int)i);
        }

        Assert.Equal(200, map.Count);

        for (ulong i = 1; i <= 200; i += 2)
        {
            Assert.True(map.Remove(i * 100003UL));
            Assert.False(map.TryGetValue(i * 100003UL, out _));
        }

        Assert.Equal(100, map.Count);
        for (ulong i = 2; i <= 200; i += 2)
        {
            Assert.True(map.TryGetValue(i * 100003UL, out int slot));
            Assert.Equal((int)i, slot);
        }
    }

    [Fact]
    public void Pinyin_PolyphoneAndInitials_MatchBothReadings_AndAsciiSkipsPool()
    {
        var pool = new PinyinPool();

        int asciiSlot = pool.TryBuildAndAdd("README.md"u8);
        Assert.Equal(-1, asciiSlot);

        int cqSlot = pool.TryBuildAndAdd(Encoding.UTF8.GetBytes("重庆银行报表.xlsx"));
        Assert.True(cqSlot >= 0);

        string full = Encoding.UTF8.GetString(pool.GetFull(cqSlot));
        string init = Encoding.UTF8.GetString(pool.GetInitials(cqSlot));
        string altFull = Encoding.UTF8.GetString(pool.GetAltFull(cqSlot));
        string altInit = Encoding.UTF8.GetString(pool.GetAltInitials(cqSlot));

        Assert.Contains("chongqingyinhangbaobiao", full + "|" + altFull, StringComparison.Ordinal);
        Assert.Contains("zhongqing", full + "|" + altFull, StringComparison.Ordinal);
        Assert.Contains("cqyhbb", init + "|" + altInit, StringComparison.Ordinal);
        Assert.Contains("zq", init + "|" + altInit, StringComparison.Ordinal);
    }

    [Fact]
    public void VolumeIndex_RootFrnRecycleBinRenameAndDeletePrecedence_BehaveCorrectly()
    {
        const ulong rootFrn = 5;
        RawUsnRecord[] initial =
        [
            new(10, rootFrn, "Work", NtfsConstants.FileAttributeDirectory, 0),
            new(11, 10, "电影素材_2026", NtfsConstants.FileAttributeDirectory, 0),
            new(12, 11, "张三简历.docx", 0, 0),
            new(13, rootFrn, "$Recycle.Bin", NtfsConstants.FileAttributeDirectory | NtfsConstants.FileAttributeHidden, 0),
            new(14, 13, "旧回收站文件.txt", 0, 0)
        ];

        using VolumeIndex index = VolumeIndex.BuildInitial(
            "D:",
            Guid.NewGuid(),
            rootFrn,
            usnJournalId: 1001,
            lastUsn: 500,
            records: initial);

        // Excluded recycle bin item must not appear.
        SearchResponse recycleSearch = index.Search(QueryParser.Parse("旧回收站"), 50, SearchFilter.All, null, CancellationToken.None);
        Assert.Empty(recycleSearch.Items);

        // Pinyin search must reconstruct full path back to root D:\.
        SearchResponse zsSearch = index.Search(QueryParser.Parse("zsjl"), 50, SearchFilter.All, null, CancellationToken.None);
        Assert.Single(zsSearch.Items);
        Assert.Equal("张三简历.docx", zsSearch.Items[0].Name);
        Assert.Equal(@"D:\Work\电影素材_2026", zsSearch.Items[0].ParentPath);

        // Moving file into $Recycle.Bin emits RENAME_NEW_NAME (not FILE_DELETE) and must hide it immediately.
        index.ApplyUsnBatch(
        [
            new(12, 13, "张三简历.docx", 0, NtfsConstants.UsnReasonRenameNewName | NtfsConstants.UsnReasonClose),
            // Short-lived temp file with FILE_CREATE | FILE_DELETE must leave no ghost entry.
            new(15, 10, "ghost_temp.tmp", 0, NtfsConstants.UsnReasonFileCreate | NtfsConstants.UsnReasonFileDelete | NtfsConstants.UsnReasonClose)
        ], newLastUsn: 600);

        Assert.Empty(index.Search(QueryParser.Parse("zsjl"), 50, SearchFilter.All, null, CancellationToken.None).Items);
        Assert.Empty(index.Search(QueryParser.Parse("ghost_temp"), 50, SearchFilter.All, null, CancellationToken.None).Items);
    }

    [Fact]
    public void VolumeIndex_ScopePathPruningIdempotencyAndCompaction_WorkCorrectly()
    {
        const ulong rootFrn = 5;
        RawUsnRecord[] initial =
        [
            new(10, rootFrn, "Work", NtfsConstants.FileAttributeDirectory, 0),
            new(11, 10, "SnapFind", NtfsConstants.FileAttributeDirectory, 0),
            new(12, 11, "README.md", 0, 0),
            new(20, rootFrn, "Other", NtfsConstants.FileAttributeDirectory, 0),
            new(21, 20, "README.md", 0, 0),
            new(22, 20, "temp1.log", 0, 0),
            new(23, 20, "temp2.log", 0, 0)
        ];

        using VolumeIndex index = VolumeIndex.BuildInitial("D:", Guid.NewGuid(), rootFrn, 1, 100, initial);

        // Idempotent replay of existing FRN 12 + delete missing FRN 999.
        index.ApplyUsnBatch(
        [
            new(12, 11, "README.md", 0, NtfsConstants.UsnReasonFileCreate | NtfsConstants.UsnReasonClose),
            new(999, 10, "missing.txt", 0, NtfsConstants.UsnReasonFileDelete | NtfsConstants.UsnReasonClose)
        ], 120);

        SearchResponse scoped = index.Search(QueryParser.Parse("readme"), 50, SearchFilter.All, @"D:\Work", CancellationToken.None);
        Assert.Single(scoped.Items);
        Assert.Equal(@"D:\Work\SnapFind", scoped.Items[0].ParentPath);

        // Delete 2 entries (> 15% of 8 nodes) and compact.
        index.ApplyUsnBatch(
        [
            new(22, 20, "temp1.log", 0, NtfsConstants.UsnReasonFileDelete | NtfsConstants.UsnReasonClose),
            new(23, 20, "temp2.log", 0, NtfsConstants.UsnReasonFileDelete | NtfsConstants.UsnReasonClose)
        ], 150);

        Assert.True(index.CompactIfNeeded(0.15));
        Assert.Equal(5, index.ActiveCount);

        SearchResponse afterCompact = index.Search(QueryParser.Parse("readme"), 50, SearchFilter.All, @"D:\Work", CancellationToken.None);
        Assert.Single(afterCompact.Items);
        Assert.Equal(@"D:\Work\SnapFind", afterCompact.Items[0].ParentPath);
    }

    [Fact]
    public void BinarySnapshotStore_SaveAndLoad_PreservesTreeAndLastUsn()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Snap_{Guid.NewGuid():N}");
        try
        {
            var store = new BinarySnapshotStore(tempDir);
            Guid volGuid = Guid.NewGuid();
            const ulong rootFrn = 5;

            using VolumeIndex original = VolumeIndex.BuildInitial(
                "C:",
                volGuid,
                rootFrn,
                usnJournalId: 778899,
                lastUsn: 123456,
                records:
                [
                    new(100, rootFrn, "Projects", NtfsConstants.FileAttributeDirectory, 0),
                    new(101, 100, "重庆银行报表.xlsx", 0, 0)
                ]);

            store.Save(original);

            using VolumeIndex? loaded = store.TryLoad("C:", volGuid, expectedUsnJournalId: 778899);
            Assert.NotNull(loaded);
            Assert.Equal(123456, loaded!.LastUsn);

            SearchResponse hit = loaded.Search(QueryParser.Parse("cqyh"), 20, SearchFilter.All, null, CancellationToken.None);
            Assert.Single(hit.Items);
            Assert.Equal("重庆银行报表.xlsx", hit.Items[0].Name);
            Assert.Equal(@"C:\Projects", hit.Items[0].ParentPath);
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
