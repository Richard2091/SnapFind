using SnapFind.Core.Frecency;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class FrecencyStoreTests
{
    [Fact]
    public async Task RecentFiles_DoNotMatchParentAloneOrCrossWordAbbreviations()
    {
        DirectoryInfo temp = Directory.CreateTempSubdirectory();
        try
        {
            await using var store = new FrecencyStore(Path.Combine(temp.FullName, "history.db"));
            await store.InitializeAsync();
            await store.RecordLaunchAsync(@"D:\Projects\boss-station.zip", "boss-station.zip", @"D:\Projects", false, "file");
            Assert.Empty(store.QueryHot("projects"));
            Assert.Empty(store.QueryHot("bsstn"));
            Assert.Single(store.QueryHot("bss stn"));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public async Task SqlitePersistence_DecayBoostAndLocalPruning_WorkCorrectly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Frecency_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string dbPath = Path.Combine(tempDir, "frecency.db");
        string realFile = Path.Combine(tempDir, "readme.md");
        string ghostFile = Path.Combine(tempDir, "deleted_readme.md");
        await File.WriteAllTextAsync(realFile, "hello");

        try
        {
            long nowTicks = DateTime.UtcNow.Ticks;
            long oldTicks = DateTime.UtcNow.AddDays(-21).Ticks;

            await using (var store1 = new FrecencyStore(dbPath))
            {
                await store1.InitializeAsync();
                await store1.RecordLaunchAsync(realFile, "readme.md", tempDir, false, "file", nowTicks);
                await store1.RecordLaunchAsync(realFile, "readme.md", tempDir, false, "file", nowTicks);
                await store1.RecordLaunchAsync(ghostFile, "deleted_readme.md", tempDir, false, "file", oldTicks);
                await store1.RecordLaunchAsync(@"\\fileserver\share\readme.md", "readme.md", @"\\fileserver\share", false, "file", oldTicks);
            }

            // Re-open from SQLite disk to verify durability and decay ordering.
            await using var store2 = new FrecencyStore(dbPath);
            await store2.InitializeAsync();
            Assert.Equal(3, store2.Count);

            IReadOnlyList<HotMatch> hot = store2.QueryHot("readme");
            Assert.Equal(3, hot.Count);
            Assert.Equal(realFile, hot[0].Entry.ItemKey);

            // Pruning must delete ghostFile, keep realFile, and skip \\fileserver UNC path!
            int pruned = await store2.PruneMissingLocalPathsAsync([realFile, ghostFile, @"\\fileserver\share\readme.md"]);
            Assert.Equal(1, pruned);
            Assert.Equal(2, store2.Count);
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
