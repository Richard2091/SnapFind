using System.IO.Pipes;
using SnapFind.Engine;
using SnapFind.Engine.Ntfs;
using SnapFind.Protocol;

namespace SnapFind.Service;

/// <summary>
/// Hosting-agnostic server body shared by the SCM (<c>--service</c>) and foreground (<c>--standalone</c>) paths.
/// </summary>
public static class ServerRunner
{
    public const int ExitOk = 0;
    public const int ExitAlreadyRunning = 2;
    public const int ExitPipeUnavailable = 3;

    /// <summary>
    /// Runs synchronously on the calling thread so the single-instance mutex is acquired and released on the same thread.
    /// </summary>
    /// <param name="onListening">Invoked once the first pipe instance exists (the SCM path reports RUNNING here).</param>
    public static int Run(ServiceOptions options, Action onListening, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onListening);

        string sanitizedPipe = string.Concat(options.PipeName.Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' ? ch : '_'));
        using Mutex instanceMutex = AcquireSingleInstanceMutex(sanitizedPipe, out bool createdNew);
        if (!createdNew)
        {
            return ExitAlreadyRunning;
        }

        try
        {
            return RunAsync(options, onListening, cancellationToken).GetAwaiter().GetResult();
        }
        finally
        {
            instanceMutex.ReleaseMutex();
        }
    }

    private static async Task<int> RunAsync(ServiceOptions options, Action onListening, CancellationToken cancellationToken)
    {
        using var shutdownCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        Task? watchdogTask = null;
        if (options.Standalone && options.ParentPid is int parentPid)
        {
            watchdogTask = ParentProcessWatchdog.MonitorAsync(parentPid, shutdownCts);
        }

        NtfsIndexEngine? ntfsEngine = options.UseMock ? null : new NtfsIndexEngine();
        IIndexEngine engine = ntfsEngine is not null ? ntfsEngine : new MockIndexEngine();

        Task? watchPolicy = null;
        try
        {
            var hostOptions = new PipeServerHostOptions { FilterOtherUserProfiles = options.FilterOtherUserProfiles };
            await using var host = new PipeServerHost(options.PipeName, options.Standalone, engine, hostOptions);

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

            NamedPipeServerStream firstInstance;
            try
            {
                firstInstance = host.CreateListeningInstance(firstInstance: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Pipe name already taken (another SnapFind.Service, or a squatter): refuse to share it.
                return ExitPipeUnavailable;
            }

            onListening();
            if (ntfsEngine is not null)
            {
                var rules = MachineExclusions.Current;
                ntfsEngine.SetExclusions(rules);
                ntfsEngine.StartIndexing();
                watchPolicy = WatchPolicyAsync(ntfsEngine, rules, shutdownCts.Token);
            }

            await host.RunAsync(firstInstance, shutdownCts.Token).ConfigureAwait(false);
            return ExitOk;
        }
        finally
        {
            await shutdownCts.CancelAsync().ConfigureAwait(false);
            if (watchPolicy is not null) await watchPolicy.ConfigureAwait(false);
            if (ntfsEngine is not null)
            {
                await ntfsEngine.DisposeAsync().ConfigureAwait(false);
            }

            if (watchdogTask is not null)
            {
                await watchdogTask.ConfigureAwait(false);
            }
        }
    }

    private static async Task WatchPolicyAsync(NtfsIndexEngine engine, IReadOnlyList<FileRule> previous, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var rules = MachineExclusions.Current;
                if (ReferenceEquals(previous, rules)) continue;
                engine.SetExclusions(rules);
                previous = rules;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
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
