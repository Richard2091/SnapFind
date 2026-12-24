using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using SnapFind.Engine.Search;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;

namespace SnapFind.Engine.Ntfs;

/// <summary>
/// Coordinates NTFS journal workers and directory-based workers across mounted volumes.
/// </summary>
public sealed class NtfsIndexEngine : IIndexEngine, IAsyncDisposable
{
    private sealed class VolumeSlot : IDisposable
    {
        public required string DriveLetter { get; init; }
        public required string RootPath { get; init; }
        public volatile VolumeState State;
        public Guid Identity;
        public bool DirectoryMode;
        public bool External;
        public readonly CancellationTokenSource Stop = new();
        public void Dispose() => Stop.Dispose();
        public Task Worker = Task.CompletedTask;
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
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var targets = DiscoverDrives();
                foreach (var slot in _volumes.Values)
                {
                    if (targets.Any(t => t.DriveLetter == slot.DriveLetter && t.Identity == slot.Identity &&
                        t.DirectoryMode == slot.DirectoryMode && t.External == slot.External)) continue;
                    _volumes.TryRemove(slot.DriveLetter, out _);
                    await StopWorkerAsync(slot).ConfigureAwait(false);
                }
                foreach (var slot in targets)
                {
                    if (!_volumes.TryAdd(slot.DriveLetter, slot)) { slot.Dispose(); continue; }
                    slot.Worker = Task.Run(() => RunVolumeLifecycleAsync(slot, slot.Stop.Token), slot.Stop.Token);
                }
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
        }
        finally
        {
            var workers = _volumes.Values.ToArray();
            _volumes.Clear();
            await Task.WhenAll(workers.Select(StopWorkerAsync)).ConfigureAwait(false);
        }
    }

    private static async Task StopWorkerAsync(VolumeSlot slot)
    {
        await slot.Stop.CancelAsync().ConfigureAwait(false);
        try { await slot.Worker.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        finally { slot.Dispose(); }
        // In-flight searches retain their snapshot until they finish.
    }

    private void Publish(VolumeSlot slot, VolumeIndex index)
    {
        lock (_exclusionLock)
        {
            index.SetExclusions(_exclusions);
            Interlocked.Exchange(ref slot.Index, index);
        }
    }

    private void Ready(VolumeSlot slot, VolumeIndex index, long start)
    {
        slot.StartupMs = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 2);
        slot.State = VolumeState.Watching;
        IndexProgress?.Invoke(new IndexProgressEvent(slot.DriveLetter, index.ActiveCount, 100));
        var volumes = _volumes.Values;
        if (volumes.All(v => v.State == VolumeState.Watching))
            IndexReady?.Invoke(new IndexReadyEvent(volumes.Count, volumes.Sum(v => (long)(v.Index?.ActiveCount ?? 0)), slot.StartupMs.Value));
    }

    private async Task RunVolumeLifecycleAsync(VolumeSlot slot, CancellationToken ct)
    {
        string drive = slot.DriveLetter, root = slot.RootPath;
        long start = Stopwatch.GetTimestamp();

        while (!ct.IsCancellationRequested)
        {
            try
            {
                slot.State = VolumeState.Scanning;
                slot.ErrorMessage = null;

                if (slot.DirectoryMode)
                {
                    await RunDirectoryAsync(slot, start, ct).ConfigureAwait(false);
                    continue;
                }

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

                Publish(slot, index);
                slot.SnapshotHit = snapshotHit;
                Ready(slot, index, start);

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

    private async Task RunDirectoryAsync(VolumeSlot slot, long start, CancellationToken ct)
    {
        string drive = slot.DriveLetter;
        bool cache = !slot.External && slot.Identity != Guid.Empty;
        if (cache && slot.Index == null &&
            _snapshotStore.TryLoad(drive, slot.Identity, DirectoryCatalog.SnapshotMarker, _extraExcludedNames) is { } saved)
        {
            Publish(slot, saved);
            slot.SnapshotHit = true;
        }

        // Start listening before walking the tree. Replay changes made during the scan.
        using var monitor = new DirectoryMonitor(slot.RootPath);
        var catalog = new DirectoryCatalog(slot.RootPath);
        var records = catalog.Scan(ct, n => IndexProgress?.Invoke(new IndexProgressEvent(drive, n, 50)));
        ct.ThrowIfCancellationRequested();
        var index = VolumeIndex.BuildInitial(drive, slot.Identity, DirectoryCatalog.RootId,
            DirectoryCatalog.SnapshotMarker, 0, records, _extraExcludedNames, Volatile.Read(ref _exclusions));
        records.Clear();
        records.TrimExcess();
        bool Update()
        {
            if (!monitor.TryDrain(out var parents)) return false;
            if (parents.Count != 0)
            {
                var changes = catalog.Reconcile(parents, ct);
                if (changes.Count > 0) index.ApplyUsnBatch(changes, 0);
            }
            return true;
        }
        bool complete = Update();
        ct.ThrowIfCancellationRequested();
        Publish(slot, index);
        if (!complete) { await Task.Delay(2000, ct).ConfigureAwait(false); return; }
        if (cache)
        {
            try { _snapshotStore.Save(index); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { slot.ErrorMessage = "无法保存索引缓存，搜索仍可用。"; }
        }
        Ready(slot, index, start);
        if (!monitor.CanWatch)
        {
            slot.ErrorMessage = "无法监听文件变化，已改为定期扫描。";
            await Task.Delay(TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
            return;
        }
        var since = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(since) < TimeSpan.FromHours(6))
        {
            await Task.Delay(350, ct).ConfigureAwait(false);
            if (!Update()) return;
            index.CompactIfNeeded();
        }
    }

    internal static bool Supports(DriveType type, string format, bool usb, bool includeExternal) =>
        type is DriveType.Fixed or DriveType.Removable &&
        (includeExternal || (type == DriveType.Fixed && !usb)) &&
        (format.Equals("NTFS", StringComparison.OrdinalIgnoreCase) ||
         format.Equals("exFAT", StringComparison.OrdinalIgnoreCase) ||
         format.Equals("FAT32", StringComparison.OrdinalIgnoreCase));

    private List<VolumeSlot> DiscoverDrives()
    {
        List<VolumeSlot> drives = [];
        bool includeExternal = RemovablePolicy.Enabled;
        foreach (DriveInfo info in DriveInfo.GetDrives())
        {
            try
            {
                string drive = info.Name.TrimEnd('\\', '/').ToUpperInvariant();
                if (_driveFilter != null && !_driveFilter.Any(f => string.Equals(f.TrimEnd('\\', '/'), drive, StringComparison.OrdinalIgnoreCase))) continue;
                var type = info.DriveType;
                if (type is not (DriveType.Fixed or DriveType.Removable) || !info.IsReady) continue;
                bool external = type == DriveType.Removable || NtfsVolumeScanner.IsExternal(drive);
                string format = info.DriveFormat;
                if (!Supports(type, format, external, includeExternal)) continue;
                drives.Add(new VolumeSlot
                {
                    DriveLetter = drive, RootPath = info.Name, Identity = NtfsVolumeScanner.GetVolumeGuid(info.Name),
                    External = external, DirectoryMode = external || !format.Equals("NTFS", StringComparison.OrdinalIgnoreCase),
                    State = VolumeState.Scanning
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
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
        StartIndexing();
        string target = string.IsNullOrWhiteSpace(driveLetter) ? "all supported volumes" : driveLetter.Trim();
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
    }
}
