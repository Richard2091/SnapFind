using SnapFind.Engine.Ntfs;
using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class DirectoryCatalogTests
{
    [Theory]
    [InlineData(DriveType.Fixed, "exFAT", false, false, true)]
    [InlineData(DriveType.Fixed, "NTFS", false, false, true)]
    [InlineData(DriveType.Fixed, "FAT32", false, false, true)]
    [InlineData(DriveType.Fixed, "exFAT", true, false, false)]
    [InlineData(DriveType.Fixed, "exFAT", true, true, true)]
    [InlineData(DriveType.Removable, "exFAT", false, false, false)]
    [InlineData(DriveType.Removable, "FAT32", false, true, true)]
    [InlineData(DriveType.Network, "NTFS", false, true, false)]
    [InlineData(DriveType.Fixed, "ReFS", false, true, false)]
    public void DriveSelection(DriveType type, string format, bool usb, bool enabled, bool expected) =>
        Assert.Equal(expected, NtfsIndexEngine.Supports(type, format, usb, enabled));

    [Fact]
    public void ScanAndReconcileSubtrees()
    {
        string root = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N")) + Path.DirectorySeparatorChar;
        string folder = Path.Combine(root, "资料");
        string nested = Path.Combine(folder, "文档");
        string moved = Path.Combine(root, "归档");
        Directory.CreateDirectory(nested);
        try
        {
            File.WriteAllText(Path.Combine(nested, "合同.txt"), "ok");
            var catalog = new DirectoryCatalog(root);
            Guid volume = Guid.NewGuid();
            using var index = VolumeIndex.BuildInitial("E:", volume, DirectoryCatalog.RootId,
                DirectoryCatalog.SnapshotMarker, 0, catalog.Scan(default));
            SearchResultDto Find() => Assert.Single(index.Search(QueryParser.Parse("合同"), 10, SearchFilter.File, null, default).Items);
            Assert.Equal(@"E:\资料\文档", Find().ParentPath);
            var store = new BinarySnapshotStore(Path.Combine(root, "cache"));
            store.Save(index);
            using var saved = store.TryLoad("E:", volume, DirectoryCatalog.SnapshotMarker);
            Assert.Equal(3, saved!.ActiveCount);
            Assert.Null(store.TryLoad("E:", Guid.NewGuid(), DirectoryCatalog.SnapshotMarker));
            Directory.Delete(Path.Combine(root, "cache"), true);
            Directory.Move(folder, moved);
            index.ApplyUsnBatch(catalog.Reconcile([root, nested, moved], default), 0);
            Assert.Equal(@"E:\归档\文档", Find().ParentPath);
            Assert.Empty(catalog.Reconcile([root, moved], default));
            Directory.Delete(moved, true);
            index.ApplyUsnBatch(catalog.Reconcile([root], default), 0);
            Assert.Equal(0, index.ActiveCount);
            Assert.Throws<OperationCanceledException>(() => catalog.Scan(new CancellationToken(true)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task WatcherReportsBothParentsOnMove()
    {
        string root = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        string target = Path.Combine(root, "new");
        Directory.CreateDirectory(target);
        try
        {
            File.WriteAllText(Path.Combine(root, "before.txt"), "ok");
            using var monitor = new DirectoryMonitor(root);
            Assert.True(monitor.CanWatch);
            File.Move(Path.Combine(root, "before.txt"), Path.Combine(target, "after.txt"));
            HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < 100 && changed.Count < 2; i++)
            {
                await Task.Delay(50);
                Assert.True(monitor.TryDrain(out var batch));
                changed.UnionWith(batch);
            }
            Assert.Contains(root, changed);
            Assert.Contains(target, changed);
        }
        finally { Directory.Delete(root, true); }
    }
}
