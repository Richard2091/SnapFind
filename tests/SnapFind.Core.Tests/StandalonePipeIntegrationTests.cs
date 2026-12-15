using System.Diagnostics;
using SnapFind.Core.Ipc;
using SnapFind.Engine;
using SnapFind.Protocol;
using SnapFind.Service;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class StandalonePipeIntegrationTests
{
    [Fact]
    public async Task StatusAndSearch_RoundTripOverStandaloneNamedPipe_Succeeds()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var engine = new MockIndexEngine();
        await using var host = new PipeServerHost(pipeName, standalone: true, engine);
        var firstInstance = host.CreateListeningInstance();

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(pipeName);
        await client.ConnectAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(IpcConnectionState.Connected, client.ConnectionState);

        StatusResponse status = await client.GetStatusAsync();
        Assert.Equal("Standalone", status.ServiceMode);
        Assert.True(status.TotalEntries > 0);
        Assert.Equal(3, status.Volumes.Count);

        SearchResponse search = await client.SearchAsync(new SearchRequest("zs"));
        Assert.True(search.TotalMatched >= 2);
        Assert.Contains(search.Items, i => i.Name.Contains("张三", StringComparison.Ordinal));

        await hostCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task Connect_FallsBackToSharedPipe_WhenPerProcessPipeHasNoServer()
    {
        // Simulates the app having chosen a per-process pipe at startup while the shared task service is the one running.
        string sharedPipe = $"SnapFind.Test.Shared.{Guid.NewGuid():N}";
        string perProcessPipe = $"SnapFind.Test.PerProcess.{Guid.NewGuid():N}";

        await using var host = new PipeServerHost(sharedPipe, standalone: true, new MockIndexEngine());
        var firstInstance = host.CreateListeningInstance();
        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(perProcessPipe, [sharedPipe]);
        await client.ConnectAsync(TimeSpan.FromMilliseconds(300));

        Assert.Equal(IpcConnectionState.Connected, client.ConnectionState);
        Assert.Equal(sharedPipe, client.ActivePipeName);
        StatusResponse status = await client.GetStatusAsync();
        Assert.True(status.TotalEntries > 0);

        await hostCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task Connect_Throws_WhenNoCandidatePipeHasServer()
    {
        await using var client = new SnapFindIpcClient(
            $"SnapFind.Test.None.{Guid.NewGuid():N}",
            [$"SnapFind.Test.None.{Guid.NewGuid():N}"]);

        await Assert.ThrowsAnyAsync<Exception>(() => client.ConnectAsync(TimeSpan.FromMilliseconds(100)));
        Assert.Equal(IpcConnectionState.Disconnected, client.ConnectionState);
        Assert.Null(client.ActivePipeName);
    }

    [Fact]
    public async Task Search_CancelToken_AbortsInFlightServerQueryPromptly()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var engine = new MockIndexEngine(simulatedDelay: TimeSpan.FromSeconds(4));
        await using var host = new PipeServerHost(pipeName, standalone: true, engine);
        var firstInstance = host.CreateListeningInstance();

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(pipeName);
        await client.ConnectAsync(TimeSpan.FromSeconds(3));

        // Warm up serialization & IPC path so the 120ms timer cancels an in-flight server query.
        _ = await client.GetStatusAsync();

        using var reqCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        long start = Stopwatch.GetTimestamp();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.SearchAsync(new SearchRequest("readme"), reqCts.Token));

        TimeSpan elapsed = Stopwatch.GetElapsedTime(start);
        Assert.True(elapsed < TimeSpan.FromSeconds(1.5), $"Cancellation took too long: {elapsed}");

        // Wait briefly for server handler to observe the Cancel frame.
        DateTime deadline = DateTime.UtcNow.AddSeconds(1.5);
        while (!engine.LastSearchWasCanceled && DateTime.UtcNow < deadline)
        {
            await Task.Delay(15);
        }

        Assert.True(engine.LastSearchWasCanceled);

        await hostCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task Reindex_RapidSecondCall_ReturnsRateLimitedError()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var engine = new MockIndexEngine();
        await using var host = new PipeServerHost(pipeName, standalone: true, engine);
        var firstInstance = host.CreateListeningInstance();

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(pipeName);
        await client.ConnectAsync(TimeSpan.FromSeconds(3));

        ReindexResponse first = await client.ReindexAsync(new ReindexRequest("C:"));
        Assert.True(first.Accepted);

        IpcRemoteException ex = await Assert.ThrowsAsync<IpcRemoteException>(
            () => client.ReindexAsync(new ReindexRequest("C:")));
        Assert.Equal(IpcErrorCodes.RateLimited, ex.Code);

        await hostCts.CancelAsync();
        await serverTask;
    }

    [Fact]
    public async Task ParentProcessWatchdog_WhenParentExits_CancelsWithinThreeSeconds()
    {
        using var child = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            UseShellExecute = false,
            CreateNoWindow = true
        });
        Assert.NotNull(child);
        await child!.WaitForExitAsync();

        using var shutdownCts = new CancellationTokenSource();
        Task monitor = ParentProcessWatchdog.MonitorAsync(child.Id, shutdownCts, TimeSpan.FromMilliseconds(50));

        await Task.WhenAny(monitor, Task.Delay(TimeSpan.FromSeconds(2)));
        Assert.True(shutdownCts.IsCancellationRequested);
        await monitor;
    }

    [Fact]
    public void ServiceOptions_Parse_SupportsStandaloneMockAndPipeFlags()
    {
        ServiceOptions opts = ServiceOptions.Parse(["--standalone", "--parent-pid", "1234", "--pipe", "MyPipe", "--mock"]);
        Assert.True(opts.Standalone);
        Assert.Equal(1234, opts.ParentPid);
        Assert.Equal("MyPipe", opts.PipeName);
        Assert.True(opts.UseMock);
    }

    [Fact]
    public async Task BroadcastEvent_DeliversIndexProgressAndReadyToConnectedClient()
    {
        string pipeName = $"SnapFind.Test.{Guid.NewGuid():N}";
        var engine = new MockIndexEngine();
        await using var host = new PipeServerHost(pipeName, standalone: true, engine);
        var firstInstance = host.CreateListeningInstance();

        using var hostCts = new CancellationTokenSource();
        Task serverTask = host.RunAsync(firstInstance, hostCts.Token);

        await using var client = new SnapFindIpcClient(pipeName);
        var progressTcs = new TaskCompletionSource<IndexProgressEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var readyTcs = new TaskCompletionSource<IndexReadyEvent>(TaskCreationOptions.RunContinuationsAsynchronously);

        client.IndexProgressReceived += evt => progressTcs.TrySetResult(evt);
        client.IndexReadyReceived += evt => readyTcs.TrySetResult(evt);

        await client.ConnectAsync(TimeSpan.FromSeconds(3));
        _ = await client.GetStatusAsync(); // Ensure server accepted & read loop is active.

        await host.BroadcastEventAsync(
            IpcMethods.IndexProgress,
            SnapFindJsonContext.SerializeToElement(new IndexProgressEvent("C:", 5000, 42), SnapFindJsonContext.Default.IndexProgressEvent));

        await host.BroadcastEventAsync(
            IpcMethods.IndexReady,
            SnapFindJsonContext.SerializeToElement(new IndexReadyEvent(1, 5000, 12.5), SnapFindJsonContext.Default.IndexReadyEvent));

        IndexProgressEvent progress = await progressTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        IndexReadyEvent ready = await readyTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal("C:", progress.DriveLetter);
        Assert.Equal(42, progress.Percent);
        Assert.Equal(5000, ready.TotalEntries);

        await hostCts.CancelAsync();
        await serverTask;
    }
}
