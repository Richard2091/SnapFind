using SnapFind.Engine;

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

        IIndexEngine engine = new MockIndexEngine();
        await using var host = new PipeServerHost(options.PipeName, options.Standalone, engine);
        var firstInstance = host.CreateListeningInstance();

        await host.RunAsync(firstInstance, shutdownCts.Token).ConfigureAwait(false);

        if (watchdogTask is not null)
        {
            await watchdogTask.ConfigureAwait(false);
        }

        return 0;
    }
}
