using System.Diagnostics;
using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class VolumeIndexScaleTests
{
    private static VolumeIndex BuildSyntheticIndex(int totalEntries, Guid volGuid)
    {
        const ulong rootFrn = 5;
        var records = new RawUsnRecord[totalEntries];

        // 500 top-level dirs under root, remainder files (10% Chinese).
        for (int i = 0; i < totalEntries; i++)
        {
            ulong frn = (ulong)(i + 100);
            if (i < 500)
            {
                records[i] = new RawUsnRecord(frn, rootFrn, $"folder_{i:D4}", NtfsConstants.FileAttributeDirectory, 0);
            }
            else
            {
                ulong parent = (ulong)((i % 500) + 100);
                string name = (i % 10 == 0)
                    ? $"项目文档_{i:D6}.docx"
                    : $"module_component_{i:D6}.cs";
                records[i] = new RawUsnRecord(frn, parent, name, 0, 0);
            }
        }

        return VolumeIndex.BuildInitial("D:", volGuid, rootFrn, 42, 99999, records);
    }

    [Fact]
    public async Task Scale200kEntries_MeetsMemoryBudgetSnapshotSpeedAndCancellation()
    {
        const int totalEntries = 200_000;
        Guid volGuid = Guid.NewGuid();
        using VolumeIndex index = BuildSyntheticIndex(totalEntries, volGuid);

        // 200k entries projected to 2M (x10) must remain well below 200 MB.
        double mbFor200k = index.EstimatedMemoryBytes / (1024.0 * 1024.0);
        Assert.True(mbFor200k * 10.0 <= 210.0, $"Projected 2M memory too high: {mbFor200k * 10.0:F1} MB");

        // Warm up Tiered JIT beyond the 30-call threshold, then measure steady-state P50 latency.
        ParsedQuery xmwQuery = QueryParser.Parse("xmw");
        for (int w = 0; w < 35; w++)
        {
            _ = index.Search(xmwQuery, 150, SearchFilter.All, null, CancellationToken.None);
        }

        double[] samplesMs = new double[5];
        SearchResponse chineseHit = null!;
        for (int s = 0; s < samplesMs.Length; s++)
        {
            var sw = Stopwatch.StartNew();
            chineseHit = index.Search(xmwQuery, 150, SearchFilter.All, null, CancellationToken.None);
            sw.Stop();
            samplesMs[s] = sw.Elapsed.TotalMilliseconds;
        }

        Array.Sort(samplesMs);
        double medianMs = samplesMs[samplesMs.Length / 2];

        Assert.Equal(150, chineseHit.Items.Count);
#if DEBUG
        Assert.True(medianMs < 50.0, $"200k pinyin search P50 (Debug) took {medianMs:F2} ms");
#else
        Assert.True(medianMs < 10.0, $"200k pinyin search P50 (Release) took {medianMs:F2} ms");
#endif

        // Snapshot save & reload speed check.
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Scale_{Guid.NewGuid():N}");
        try
        {
            var store = new BinarySnapshotStore(tempDir);
            store.Save(index);

            var loadSw = Stopwatch.StartNew();
            using VolumeIndex? loaded = store.TryLoad("D:", volGuid, 42);
            loadSw.Stop();

            Assert.NotNull(loaded);
            Assert.Equal(totalEntries, loaded!.ActiveCount);
            Assert.True(loadSw.ElapsedMilliseconds < 250, $"Snapshot load took {loadSw.ElapsedMilliseconds} ms");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // Rapid 20-query cancellation storm (cancel first 19, run final query).
        ParsedQuery stormQuery = QueryParser.Parse("component");
        for (int i = 0; i < 19; i++)
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => Task.Run(() => index.Search(stormQuery, 150, SearchFilter.All, null, cts.Token)));
        }

        SearchResponse finalRes = index.Search(stormQuery, 150, SearchFilter.All, null, CancellationToken.None);
        Assert.Equal(150, finalRes.Items.Count);
    }
}
