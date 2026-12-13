using SnapFind.Engine;
using SnapFind.Engine.Ntfs;
using SnapFind.Protocol;

namespace SnapFind.Service;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        ServiceOptions options = ServiceOptions.Parse(args);
        using var shutdownCts = new CancellationTokenSource();

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdownCts.Cancel();
        };

        Task? watchdogTask = null;
        if (options.Standalone && options.ParentPid is int parentPid)
        {
            watchdogTask = ParentProcessWatchdog.MonitorAsync(parentPid, shutdownCts);
        }

        NtfsIndexEngine? ntfsEngine = options.UseMock ? null : new NtfsIndexEngine();
        IIndexEngine engine = ntfsEngine is not null ? ntfsEngine : new MockIndexEngine();

        try
        {
            await using var host = new PipeServerHost(options.PipeName, options.Standalone, engine);

            if (ntfsEngine is not null)
            {
                ntfsEngine.IndexProgress += evt =>
                {
                    _ = host.BroadcastEventAsync(
                        IpcMethods.IndexProgress,
                        SnapFindJsonContext.SerializeToElement(evt, SnapFindJsonContext.Default.IndexProgressEvent));
                };
                ntfsEngine.IndexReady += evt =>
                {
                    _ = host.BroadcastEventAsync(
                        IpcMethods.IndexReady,
                        SnapFindJsonContext.SerializeToElement(evt, SnapFindJsonContext.Default.IndexReadyEvent));
                };
            }

            var firstInstance = host.CreateListeningInstance();
            ntfsEngine?.StartIndexing();

            await host.RunAsync(firstInstance, shutdownCts.Token).ConfigureAwait(false);
        }
        finally
        {
            if (ntfsEngine is not null)
            {
                await ntfsEngine.DisposeAsync().ConfigureAwait(false);
            }

            if (watchdogTask is not null)
            {
                await watchdogTask.ConfigureAwait(false);
            }
        }

        return 0;
    }
}
