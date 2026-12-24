using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;

namespace SnapFind.Engine.Ntfs;

/// <summary>
/// Real multi-volume NTFS USN indexing engine with binary snapshot catch-up and 50ms-batched incremental watch.
/// </summary>
public sealed class NtfsIndexEngine : IIndexEngine, IAsyncDisposable
{
    private sealed class VolumeSlot
    {
        public required string DriveLetter { get; init; }
        public required string RootPath { get; init; }
        public VolumeState State;
        public VolumeIndex? Index;
        public bool SnapshotHit;
        public double? StartupMs;
        public string? ErrorMessage;
    }

    private readonly ISnapshotStore _snapshotStore;
    private readonly IReadOnlyList<string>? _extraExcludedNames;
    private readonly IReadOnlyList<string>? _driveFilter;
    private readonly ConcurrentDictionary<string, VolumeSlot> _volumes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _exclusionLock = new();
    private FileRule[] _exclusions = [];

    private CancellationTokenSource? _engineCts;
    private Task? _backgroundTask;
    private bool _disposed;

    public NtfsIndexEngine(
        ISnapshotStore? snapshotStore = null,
        IReadOnlyList<string>? extraExcludedNames = null,
        IReadOnlyList<string>? driveFilter = null)
    {
        _snapshotStore = snapshotStore ?? new BinarySnapshotStore();
        _extraExcludedNames = extraExcludedNames;
        _driveFilter = driveFilter;
    }

    public event Action<IndexProgressEvent>? IndexProgress;
    public event Action<IndexReadyEvent>? IndexReady;

    public void SetExclusions(IReadOnlyList<FileRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        lock (_exclusionLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_exclusions.SequenceEqual(rules)) return;
            FileRule[] updated = [.. rules];
            foreach (VolumeSlot slot in _volumes.Values)
            {
                slot.Index?.SetExclusions(updated);
            }

            _exclusions = updated;
        }
    }

    public void StartIndexing()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_backgroundTask is not null)
        {
            return;
        }

        _engineCts = new CancellationTokenSource();
        CancellationToken ct = _engineCts.Token;
        _backgroundTask = Task.Run(() => RunAllVolumesAsync(ct), ct);
    }

    private async Task RunAllVolumesAsync(CancellationToken ct)
    {
        long totalStart = Stopwatch.GetTimestamp();
        List<(string Drive, string Root)> targets = DiscoverNtfsDrives();

        foreach ((string drive, string root) in targets)
        {
            _volumes.TryAdd(drive, new VolumeSlot
            {
                DriveLetter = drive,
                RootPath = root,
                State = VolumeState.Scanning
            });
        }

        Task[] workers = targets.Select(t => RunVolumeLifecycleAsync(t.Drive, t.Root, ct)).ToArray();

        // Emit ready event as soon as initial scan/snapshot pass completes across volumes?
        // Since RunVolumeLifecycleAsync runs the continuous watch loop, track initial pass via CountdownEvent/TaskCompletionSource.
        // Instead, let's track initial readiness cleanly!
        await Task.WhenAll(workers).ConfigureAwait(false);
        _ = totalStart;
    }

    private int _readyReportedCount;

    private async Task RunVolumeLifecycleAsync(string drive, string root, CancellationToken ct)
    {
        VolumeSlot slot = _volumes[drive];
        long start = Stopwatch.GetTimestamp();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                slot.State = VolumeState.Scanning;
                slot.ErrorMessage = null;

                using SafeFileHandle volumeHandle = NtfsVolumeScanner.OpenVolumeHandle(drive);
                Guid volGuid = NtfsVolumeScanner.GetVolumeGuid(root);
                ulong rootFrn = NtfsVolumeScanner.GetVolumeRootFrn(root);
                (ulong journalId, long nextUsn) = NtfsVolumeScanner.QueryOrCreateUsnJournal(volumeHandle);

                VolumeIndex? index = _snapshotStore.TryLoad(drive, volGuid, journalId, _extraExcludedNames);
                // Older builds stored a misaligned root FRN, hiding the whole directory tree.
                if (index is not null && index.RootFrn != rootFrn)
                {
                    index.Dispose();
                    index = null;
                }
                bool snapshotHit = index is not null;

                if (index is not null)
                {
                    try
                    {
                        List<RawUsnRecord> delta = NtfsVolumeScanner.ReadUsnDelta(volumeHandle, journalId, index.LastUsn, out long updatedUsn, ct);
                        if (delta.Count > 0 || updatedUsn > index.LastUsn)
                        {
                            index.ApplyUsnBatch(delta, updatedUsn);
                        }
                    }
                    catch (UsnJournalResetException)
                    {
                        index.Dispose();
                        index = null;
                        snapshotHit = false;
                    }
                }

                if (index is null)
                {
                    List<RawUsnRecord> records = NtfsVolumeScanner.EnumerateMft(
                        volumeHandle,
                        nextUsn,
                        scanned => IndexProgress?.Invoke(new IndexProgressEvent(drive, scanned, 50)),
                        ct);

                    index = VolumeIndex.BuildInitial(drive, volGuid, rootFrn, journalId, nextUsn, records, _extraExcludedNames,
                        Volatile.Read(ref _exclusions));
                    _snapshotStore.Save(index);
                }

                VolumeIndex? oldIndex;
                lock (_exclusionLock)
                {
                    // A rule change during snapshot catch-up or a long MFT scan must not
                    // publish an index with stale exclusions.
                    index.SetExclusions(_exclusions);
                    oldIndex = Interlocked.Exchange(ref slot.Index, index);
                }

                oldIndex?.Dispose();

                slot.SnapshotHit = snapshotHit;
                slot.StartupMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
                slot.State = VolumeState.Watching;

                IndexProgress?.Invoke(new IndexProgressEvent(drive, index.ActiveCount, 100));

                int totalVols = _volumes.Count;
                if (Interlocked.Increment(ref _readyReportedCount) == totalVols)
                {
                    long totalEntries = _volumes.Values.Sum(v => (long)(v.Index?.ActiveCount ?? 0));
                    IndexReady?.Invoke(new IndexReadyEvent(totalVols, totalEntries, slot.StartupMs ?? 0));
                }

                // Enter 50ms-batched incremental USN watch loop.
                await WatchVolumeLoopAsync(volumeHandle, slot, index, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (UnauthorizedAccessException ex)
            {
                slot.State = VolumeState.Error;
                slot.ErrorMessage = ex.Message;
                break;
            }
            catch (UsnJournalResetException)
            {
                // USN wrapped; loop around to silently re-scan this volume.
                continue;
            }
            catch (Exception ex)
            {
                slot.State = VolumeState.Error;
                slot.ErrorMessage = ex.Message;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static async Task WatchVolumeLoopAsync(
        SafeFileHandle volumeHandle,
        VolumeSlot slot,
        VolumeIndex index,
        CancellationToken ct)
    {
        long compactCounter = 0;

        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(50, ct).ConfigureAwait(false);

            List<RawUsnRecord> delta = NtfsVolumeScanner.ReadUsnDelta(
                volumeHandle,
                index.UsnJournalId,
                index.LastUsn,
                out long nextUsn,
                ct);

            if (delta.Count > 0 || nextUsn > index.LastUsn)
            {
                index.ApplyUsnBatch(delta, nextUsn);
            }

            if ((++compactCounter & 1023) == 0)
            {
                index.CompactIfNeeded();
            }

            _ = slot;
        }
    }

    private List<(string Drive, string Root)> DiscoverNtfsDrives()
    {
        List<(string Drive, string Root)> drives = [];
        foreach (DriveInfo info in DriveInfo.GetDrives())
        {
            try
            {
                if (info.DriveType != DriveType.Fixed || !info.IsReady)
                {
                    continue;
                }

                if (!string.Equals(info.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string drive = info.Name.TrimEnd('\\', '/').ToUpperInvariant();
                if (_driveFilter is not null && !_driveFilter.Any(f => string.Equals(f.TrimEnd('\\', '/'), drive, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                drives.Add((drive, info.RootDirectory.FullName));
            }
            catch
            {
                // Skip inaccessible drives gracefully.
            }
        }

        return drives;
    }

    public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        long start = Stopwatch.GetTimestamp();
        ParsedQuery parsed = QueryParser.Parse(request.Query);
        int maxResults = Math.Clamp(request.MaxResults, 1, 500);

        List<VolumeIndex> activeIndexes = [];
        foreach (VolumeSlot slot in _volumes.Values)
        {
            if (slot.Index is not null)
            {
                if (!string.IsNullOrWhiteSpace(request.ScopePath) &&
                    !request.ScopePath.StartsWith(slot.DriveLetter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                activeIndexes.Add(slot.Index);
            }
        }

        if (activeIndexes.Count == 0)
        {
            return Task.FromResult(new SearchResponse([], 0, 0));
        }

        SearchResponse SearchVolume(VolumeIndex volume) => request.Advanced != null
            ? volume.SearchAdvanced(parsed, request, cancellationToken)
            : volume.Search(parsed, maxResults, request.Filter, request.ScopePath, cancellationToken);

        if (activeIndexes.Count == 1)
        {
            return Task.FromResult(SearchVolume(activeIndexes[0]));
        }

        var perVolumeResults = new SearchResponse[activeIndexes.Count];
        Parallel.For(0, activeIndexes.Count, new ParallelOptions { CancellationToken = cancellationToken }, i =>
        {
            perVolumeResults[i] = SearchVolume(activeIndexes[i]);
        });

        List<SearchResultDto> merged = [];
        int totalMatched = 0;
        foreach (SearchResponse res in perVolumeResults)
        {
            totalMatched += res.TotalMatched;
            merged.AddRange(res.Items);
        }

        merged.Sort(static (a, b) => b.BaseScore.CompareTo(a.BaseScore));
        if (merged.Count > maxResults)
        {
            merged.RemoveRange(maxResults, merged.Count - maxResults);
        }

        double elapsed = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 3);
        return Task.FromResult(new SearchResponse(merged, totalMatched, elapsed));
    }

    public StatusResponse GetStatus(string? serviceMode = null)
    {
        List<VolumeStatusDto> volumes = [];
        long totalEntries = 0;

        foreach (VolumeSlot slot in _volumes.Values.OrderBy(v => v.DriveLetter, StringComparer.OrdinalIgnoreCase))
        {
            int count = slot.Index?.ActiveCount ?? 0;
            totalEntries += count;
            volumes.Add(new VolumeStatusDto(
                slot.DriveLetter,
                slot.State,
                count,
                slot.SnapshotHit,
                slot.StartupMs,
                slot.ErrorMessage));
        }

        return new StatusResponse(
            volumes,
            totalEntries,
            Environment.WorkingSet,
            serviceMode ?? "NtfsEngine");
    }

    public async Task<ReindexResponse> TriggerReindexAsync(string? driveLetter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await StopIndexingAsync().ConfigureAwait(false);
        Interlocked.Exchange(ref _readyReportedCount, 0);
        StartIndexing();
        string target = string.IsNullOrWhiteSpace(driveLetter) ? "all NTFS volumes" : driveLetter.Trim();
        return new ReindexResponse(true, $"Reindex started for {target}.");
    }

    private async Task StopIndexingAsync()
    {
        if (_engineCts is not null)
        {
            await _engineCts.CancelAsync().ConfigureAwait(false);
            _engineCts.Dispose();
            _engineCts = null;
        }

        if (_backgroundTask is not null)
        {
            try
            {
                await _backgroundTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore shutdown cancellation.
            }

            _backgroundTask = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await StopIndexingAsync().ConfigureAwait(false);
        foreach (VolumeSlot slot in _volumes.Values)
        {
            slot.Index?.Dispose();
        }
    }
}
