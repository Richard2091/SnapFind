using System.Collections.Concurrent;
using SnapFind.Core.Frecency;

namespace SnapFind.Core.Metadata;

/// <summary>
/// Short-lived cache of last-write times used by the "modified time" sort rule.
/// Probing runs off-thread under a hard time budget and a single-flight gate, so a slow or
/// sleeping disk can never stall a search; items not probed in time simply sort as "unknown".
/// </summary>
public sealed class FileTimestampCache : IDisposable
{
    private const int Capacity = 8_192;
    private static readonly long TtlTicks = TimeSpan.FromMinutes(2).Ticks;
    private static readonly long MinValidTicks = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    private readonly ConcurrentDictionary<string, Entry> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _probeGate = new(1, 1);
    private readonly Func<string, long?> _probe;

    public FileTimestampCache()
        : this(DefaultProbe)
    {
    }

    /// <param name="probe">Returns UTC ticks of the last write, or <c>null</c> when the path is missing/unreadable.</param>
    public FileTimestampCache(Func<string, long?> probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    private readonly record struct Entry(long? ModifiedUtcTicks, long FetchedAtUtcTicks);

    public bool TryGet(string path, out long? modifiedUtcTicks)
    {
        if (_map.TryGetValue(path, out Entry entry) && IsFresh(entry, DateTime.UtcNow.Ticks))
        {
            modifiedUtcTicks = entry.ModifiedUtcTicks;
            return true;
        }

        modifiedUtcTicks = null;
        return false;
    }

    /// <summary>
    /// Probes uncached local paths, waiting at most <paramref name="budget"/>. Work that overruns the budget keeps
    /// filling the cache in the background, and later calls are skipped until it finishes.
    /// </summary>
    public async Task PrefetchAsync(IEnumerable<string> paths, TimeSpan budget, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        long now = DateTime.UtcNow.Ticks;
        List<string> pending = [];
        foreach (string path in paths)
        {
            if (FrecencyStore.IsLocalFileSystemPath(path) &&
                (!_map.TryGetValue(path, out Entry entry) || !IsFresh(entry, now)))
            {
                pending.Add(path);
            }
        }

        if (pending.Count == 0 || !await _probeGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        Task probeTask = Task.Run(() =>
        {
            try
            {
                foreach (string path in pending)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    Store(path, SafeProbe(path));
                }
            }
            finally
            {
                try
                {
                    _probeGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Disposed during shutdown while the probe was still running.
                }
            }
        }, CancellationToken.None);

        try
        {
            await probeTask.WaitAsync(budget, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Budget exhausted: rank with what we have, the background probe keeps warming the cache.
        }
    }

    private long? SafeProbe(string path)
    {
        try
        {
            return _probe(path);
        }
        catch
        {
            return null;
        }
    }

    private void Store(string path, long? modifiedUtcTicks)
    {
        if (_map.Count >= Capacity)
        {
            _map.Clear();
        }

        _map[path] = new Entry(modifiedUtcTicks, DateTime.UtcNow.Ticks);
    }

    private static bool IsFresh(Entry entry, long nowTicks) => nowTicks - entry.FetchedAtUtcTicks < TtlTicks;

    private static long? DefaultProbe(string path)
    {
        // GetLastWriteTimeUtc works for both files and directories and returns 1601-01-01 for missing paths.
        long ticks = File.GetLastWriteTimeUtc(path).Ticks;
        return ticks < MinValidTicks ? null : ticks;
    }

    public void Dispose() => _probeGate.Dispose();
}
