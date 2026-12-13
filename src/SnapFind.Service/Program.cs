using SnapFind.Engine;
using SnapFind.Engine.Ntfs;
using SnapFind.Protocol;

namespace SnapFind.Service;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        ServiceOptions options = ServiceOptions.Parse(args);
        string sanitizedPipe = string.Concat(options.PipeName.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' ? ch : '_'));
        using Mutex instanceMutex = AcquireSingleInstanceMutex(sanitizedPipe, out bool createdNew);
        if (!createdNew)
        {
            return 0;
        }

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

            try
            {
                instanceMutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if already released on thread exit.
            }
        }

        return 0;
    }

    private static Mutex AcquireSingleInstanceMutex(string sanitizedPipe, out bool createdNew)
    {
        try
        {
            return new Mutex(initiallyOwned: true, $@"Global\SnapFind.Service.{sanitizedPipe}", out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            return new Mutex(initiallyOwned: true, $@"Local\SnapFind.Service.{sanitizedPipe}", out createdNew);
        }
    }
}
