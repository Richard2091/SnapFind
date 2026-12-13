using SnapFind.Engine.Ntfs;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;
using Xunit;

namespace SnapFind.Engine.Tests;

public sealed class NtfsEngineTests
{
    [Fact]
    public async Task NtfsIndexEngine_GracefullyHandlesNonElevatedOrAccessibleDrives()
    {
        string tempSnapDir = Path.Combine(Path.GetTempPath(), $"SnapFind_NtfsTest_{Guid.NewGuid():N}");
        try
        {
            var store = new BinarySnapshotStore(tempSnapDir);
            await using var engine = new NtfsIndexEngine(store, driveFilter: ["C:"]);
            engine.StartIndexing();

            // Wait briefly for initial drive open / access check.
            await Task.Delay(150);

            StatusResponse status = engine.GetStatus("Test");
            Assert.Equal("Test", status.ServiceMode);

            // Search must never throw even if non-elevated volume returned VolumeState.Error.
            SearchResponse res = await engine.SearchAsync(new SearchRequest("readme"));
            Assert.NotNull(res.Items);
        }
        finally
        {
            if (Directory.Exists(tempSnapDir))
            {
                Directory.Delete(tempSnapDir, recursive: true);
            }
        }
    }
}
