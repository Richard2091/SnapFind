using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SnapFind.Engine.Pinyin;
using SnapFind.Engine.Search;
using SnapFind.Protocol;

namespace SnapFind.Engine.Storage;

/// <summary>
/// Thread-safe per-NTFS-volume in-memory index backed by zero-GC FileNode[] + Utf8NameArena + PinyinPool.
/// </summary>
public sealed class VolumeIndex : IDisposable
{
    private static readonly string[] DefaultExcludedRoots =
    [
        "$Recycle.Bin",
        "System Volume Information",
        "$Extend"
    ];

    private readonly ReaderWriterLockSlim _rwLock = new(LockRecursionPolicy.NoRecursion);
    private readonly List<FileNode> _nodes;
    private Utf8NameArena _arena;
    private PinyinPool _pinyinPool;
    private FrnMap _frnToSlot;
    private readonly HashSet<string> _excludedRootNames;
    private int _tombstoneCount;

    private VolumeIndex(
        string driveLetter,
        Guid volumeGuid,
        ulong rootFrn,
        ulong usnJournalId,
        long lastUsn,
        List<FileNode> nodes,
        Utf8NameArena arena,
        PinyinPool pinyinPool,
        FrnMap frnToSlot,
        int tombstoneCount,
        IEnumerable<string>? extraExcludedNames)
    {
        DriveLetter = driveLetter;
        VolumeGuid = volumeGuid;
        RootFrn = rootFrn;
        UsnJournalId = usnJournalId;
        LastUsn = lastUsn;
        _nodes = nodes;
        _arena = arena;
        _pinyinPool = pinyinPool;
        _frnToSlot = frnToSlot;
        _tombstoneCount = tombstoneCount;
        _excludedRootNames = new HashSet<string>(DefaultExcludedRoots, StringComparer.OrdinalIgnoreCase);
        if (extraExcludedNames is not null)
        {
            foreach (string ex in extraExcludedNames)
            {
                string trimmed = ex.Trim('\\', '/');
                if (!string.IsNullOrEmpty(trimmed))
                {
                    _excludedRootNames.Add(trimmed);
                }
            }
        }
    }

    public string DriveLetter { get; }
    public Guid VolumeGuid { get; }
    public ulong RootFrn { get; }
    public ulong UsnJournalId { get; }
    public long LastUsn { get; private set; }

    public int ActiveCount
    {
        get
        {
            _rwLock.EnterReadLock();
            try
            {
                return Math.Max(0, _nodes.Count - 1 - _tombstoneCount);
            }
            finally
            {
                _rwLock.ExitReadLock();
            }
        }
    }

    public long EstimatedMemoryBytes
    {
        get
        {
            _rwLock.EnterReadLock();
            try
            {
                return (long)_nodes.Capacity * 24 +
                       _arena.AllocatedBytes +
                       _pinyinPool.AllocatedBytes +
                       (long)_frnToSlot.Count * 16;
            }
            finally
            {
                _rwLock.ExitReadLock();
            }
        }
    }

    public static VolumeIndex BuildInitial(
        string driveLetter,
        Guid volumeGuid,
        ulong rootFrn,
        ulong usnJournalId,
        long lastUsn,
        IReadOnlyList<RawUsnRecord> records,
        IEnumerable<string>? extraExcludedNames = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(driveLetter);
        ArgumentNullException.ThrowIfNull(records);

        string normalizedDrive = NormalizeDriveLetter(driveLetter);
        int capacity = records.Count + 1;
        var nodes = new List<FileNode>(capacity);
        var arena = new Utf8NameArena();
        var pinyinPool = new PinyinPool();
        var frnToSlot = new FrnMap(capacity);
        ulong[] tempParentFrns = new ulong[capacity];

        // Slot 0 is ALWAYS the NTFS volume root (MFT #5), omitted by FSCTL_ENUM_USN_DATA.
        nodes.Add(new FileNode
        {
            Frn = rootFrn,
            ParentSlot = -1,
            NameOffset = 0,
            NameLength = 0,
            PinyinSlot = -1,
            Flags = EntryFlags.IsDirectory
        });
        frnToSlot.Set(rootFrn, 0);
        tempParentFrns[0] = 0;

        byte[] utf8Scratch = ArrayPool<byte>.Shared.Rent(1024);
        try
        {
            for (int i = 0; i < records.Count; i++)
            {
                RawUsnRecord rec = records[i];
                if (rec.Frn == rootFrn || string.IsNullOrEmpty(rec.Name))
                {
                    continue;
                }

                int maxBytes = Encoding.UTF8.GetMaxByteCount(rec.Name.Length);
                if (maxBytes > utf8Scratch.Length)
                {
                    ArrayPool<byte>.Shared.Return(utf8Scratch);
                    utf8Scratch = ArrayPool<byte>.Shared.Rent(maxBytes);
                }

                int byteLen = Encoding.UTF8.GetBytes(rec.Name, utf8Scratch);
                ReadOnlySpan<byte> nameSpan = utf8Scratch.AsSpan(0, byteLen);
                int nameOffset = arena.Append(nameSpan, out ushort storedLen);
                int pinyinSlot = pinyinPool.TryBuildAndAdd(nameSpan);

                EntryFlags flags = EntryFlags.None;
                if ((rec.FileAttributes & NtfsConstants.FileAttributeDirectory) != 0) flags |= EntryFlags.IsDirectory;
                if ((rec.FileAttributes & (NtfsConstants.FileAttributeHidden | NtfsConstants.FileAttributeSystem)) != 0) flags |= EntryFlags.IsHiddenOrSystem;
                if (pinyinSlot >= 0) flags |= EntryFlags.HasCjk;

                int slot = nodes.Count;
                nodes.Add(new FileNode
                {
                    Frn = rec.Frn,
                    ParentSlot = -1,
                    NameOffset = nameOffset,
                    NameLength = storedLen,
                    PinyinSlot = pinyinSlot,
                    Flags = flags
                });
                frnToSlot.Set(rec.Frn, slot);
                tempParentFrns[slot] = rec.ParentFrn;
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(utf8Scratch);
        }

        // Resolve ParentSlot in a single linear pass, then discard tempParentFrns.
        Span<FileNode> nodeSpan = CollectionsMarshal.AsSpan(nodes);
        for (int slot = 1; slot < nodeSpan.Length; slot++)
        {
            if (frnToSlot.TryGetValue(tempParentFrns[slot], out int pSlot) && pSlot != slot)
            {
                nodeSpan[slot].ParentSlot = pSlot;
            }
            else
            {
                nodeSpan[slot].ParentSlot = 0; // Fallback orphan to root to avoid dangling path chains.
            }
        }

        var index = new VolumeIndex(
            normalizedDrive,
            volumeGuid,
            rootFrn,
            usnJournalId,
            lastUsn,
            nodes,
            arena,
            pinyinPool,
            frnToSlot,
            tombstoneCount: 0,
            extraExcludedNames);

        index.PropagateInitialExclusions();
        return index;
    }

    internal static VolumeIndex FromSnapshot(
        string driveLetter,
        Guid volumeGuid,
        ulong rootFrn,
        ulong usnJournalId,
        long lastUsn,
        List<FileNode> nodes,
        Utf8NameArena arena,
        PinyinPool pinyinPool,
        int tombstoneCount,
        IEnumerable<string>? extraExcludedNames)
    {
        var frnToSlot = new FrnMap(Math.Max(16, nodes.Count));
        Span<FileNode> span = CollectionsMarshal.AsSpan(nodes);
        for (int i = 0; i < span.Length; i++)
        {
            if ((span[i].Flags & EntryFlags.IsDeleted) == 0)
            {
                frnToSlot.Set(span[i].Frn, i);
            }
        }

        return new VolumeIndex(
            NormalizeDriveLetter(driveLetter),
            volumeGuid,
            rootFrn,
            usnJournalId,
            lastUsn,
            nodes,
            arena,
            pinyinPool,
            frnToSlot,
            tombstoneCount,
            extraExcludedNames);
    }

    private void PropagateInitialExclusions()
    {
        Span<FileNode> span = CollectionsMarshal.AsSpan(_nodes);
        List<int> excludedDirs = [];

        for (int slot = 1; slot < span.Length; slot++)
        {
            if (span[slot].ParentSlot == 0 && IsExcludedRootName(slot, span))
            {
                span[slot].Flags |= EntryFlags.IsExcluded;
                if ((span[slot].Flags & EntryFlags.IsDirectory) != 0)
                {
                    excludedDirs.Add(slot);
                }
            }
        }

        if (excludedDirs.Count == 0)
        {
            return;
        }

        var excludedSet = new HashSet<int>(excludedDirs);
        // Multi-pass propagation over nested subtrees (bounded by depth; almost always 1-2 passes).
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int slot = 1; slot < span.Length; slot++)
            {
                if ((span[slot].Flags & EntryFlags.IsExcluded) == 0 && excludedSet.Contains(span[slot].ParentSlot))
                {
                    span[slot].Flags |= EntryFlags.IsExcluded;
                    if ((span[slot].Flags & EntryFlags.IsDirectory) != 0)
                    {
                        excludedSet.Add(slot);
                        changed = true;
                    }
                }
            }
        }
    }

    public void ApplyUsnBatch(IReadOnlyList<RawUsnRecord> records, long newLastUsn)
    {
        ArgumentNullException.ThrowIfNull(records);
        _rwLock.EnterWriteLock();
        try
        {
            byte[] scratch = ArrayPool<byte>.Shared.Rent(1024);
            try
            {
                foreach (RawUsnRecord rec in records)
                {
                    if (rec.Frn == RootFrn)
                    {
                        continue;
                    }

                    // DELETE strictly takes precedence (handles FILE_CREATE | FILE_DELETE short-lived temp files).
                    if ((rec.UsnReason & NtfsConstants.UsnReasonFileDelete) != 0)
                    {
                        if (_frnToSlot.TryGetValue(rec.Frn, out int delSlot))
                        {
                            Span<FileNode> span = CollectionsMarshal.AsSpan(_nodes);
                            span[delSlot].Flags |= EntryFlags.IsDeleted;
                            _tombstoneCount++;
                            _frnToSlot.Remove(rec.Frn);
                        }

                        continue;
                    }

                    if (string.IsNullOrEmpty(rec.Name))
                    {
                        continue;
                    }

                    int parentSlot = _frnToSlot.TryGetValue(rec.ParentFrn, out int resolvedParent) ? resolvedParent : 0;
                    int maxBytes = Encoding.UTF8.GetMaxByteCount(rec.Name.Length);
                    if (maxBytes > scratch.Length)
                    {
                        ArrayPool<byte>.Shared.Return(scratch);
                        scratch = ArrayPool<byte>.Shared.Rent(maxBytes);
                    }

                    int byteLen = Encoding.UTF8.GetBytes(rec.Name, scratch);
                    ReadOnlySpan<byte> nameSpan = scratch.AsSpan(0, byteLen);
                    int nameOffset = _arena.Append(nameSpan, out ushort storedLen);
                    int pinyinSlot = _pinyinPool.TryBuildAndAdd(nameSpan);

                    EntryFlags flags = EntryFlags.None;
                    if ((rec.FileAttributes & NtfsConstants.FileAttributeDirectory) != 0) flags |= EntryFlags.IsDirectory;
                    if ((rec.FileAttributes & (NtfsConstants.FileAttributeHidden | NtfsConstants.FileAttributeSystem)) != 0) flags |= EntryFlags.IsHiddenOrSystem;
                    if (pinyinSlot >= 0) flags |= EntryFlags.HasCjk;

                    bool parentExcluded = parentSlot >= 0 && (_nodes[parentSlot].Flags & EntryFlags.IsExcluded) != 0;
                    bool rootExcluded = parentSlot == 0 && _excludedRootNames.Contains(rec.Name);
                    if (parentExcluded || rootExcluded)
                    {
                        flags |= EntryFlags.IsExcluded;
                    }

                    if (_frnToSlot.TryGetValue(rec.Frn, out int existingSlot))
                    {
                        // Idempotent in-place update (O(1) directory rename without touching children).
                        Span<FileNode> span = CollectionsMarshal.AsSpan(_nodes);
                        bool wasExcluded = (span[existingSlot].Flags & EntryFlags.IsExcluded) != 0;
                        bool nowExcluded = (flags & EntryFlags.IsExcluded) != 0;

                        span[existingSlot].ParentSlot = parentSlot == existingSlot ? 0 : parentSlot;
                        span[existingSlot].NameOffset = nameOffset;
                        span[existingSlot].NameLength = storedLen;
                        span[existingSlot].PinyinSlot = pinyinSlot;
                        span[existingSlot].Flags = flags;

                        if (wasExcluded != nowExcluded && (flags & EntryFlags.IsDirectory) != 0)
                        {
                            PropagateDirectoryExclusion(existingSlot, nowExcluded);
                        }
                    }
                    else
                    {
                        int newSlot = _nodes.Count;
                        _nodes.Add(new FileNode
                        {
                            Frn = rec.Frn,
                            ParentSlot = parentSlot == newSlot ? 0 : parentSlot,
                            NameOffset = nameOffset,
                            NameLength = storedLen,
                            PinyinSlot = pinyinSlot,
                            Flags = flags
                        });
                        _frnToSlot.Set(rec.Frn, newSlot);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }

            if (newLastUsn > LastUsn)
            {
                LastUsn = newLastUsn;
            }
        }
        finally
        {
            _rwLock.ExitWriteLock();
        }
    }

    private void PropagateDirectoryExclusion(int rootDirSlot, bool exclude)
    {
        Span<FileNode> span = CollectionsMarshal.AsSpan(_nodes);
        var targetDirs = new HashSet<int> { rootDirSlot };
        bool changed = true;

        while (changed)
        {
            changed = false;
            for (int slot = 1; slot < span.Length; slot++)
            {
                if ((span[slot].Flags & EntryFlags.IsDeleted) != 0) continue;
                if (targetDirs.Contains(span[slot].ParentSlot))
                {
                    if (exclude)
                    {
                        span[slot].Flags |= EntryFlags.IsExcluded;
                    }
                    else
                    {
                        span[slot].Flags &= ~EntryFlags.IsExcluded;
                    }

                    if ((span[slot].Flags & EntryFlags.IsDirectory) != 0 && targetDirs.Add(slot))
                    {
                        changed = true;
                    }
                }
            }
        }
    }

    public bool CompactIfNeeded(double thresholdRatio = 0.15)
    {
        _rwLock.EnterWriteLock();
        try
        {
            if (_nodes.Count <= 1 || _tombstoneCount < _nodes.Count * thresholdRatio)
            {
                return false;
            }

            int liveCount = _nodes.Count - _tombstoneCount;
            var newNodes = new List<FileNode>(liveCount);
            var newArena = new Utf8NameArena();
            var newPinyin = new PinyinPool();
            var newMap = new FrnMap(liveCount);
            int[] oldToNew = ArrayPool<int>.Shared.Rent(_nodes.Count);

            try
            {
                Array.Fill(oldToNew, -1, 0, _nodes.Count);
                Span<FileNode> oldSpan = CollectionsMarshal.AsSpan(_nodes);

                for (int i = 0; i < oldSpan.Length; i++)
                {
                    if ((oldSpan[i].Flags & EntryFlags.IsDeleted) != 0) continue;

                    int newSlot = newNodes.Count;
                    oldToNew[i] = newSlot;

                    ReadOnlySpan<byte> nameSpan = _arena.GetSpan(oldSpan[i].NameOffset, oldSpan[i].NameLength);
                    int nameOffset = newArena.Append(nameSpan, out ushort nameLen);
                    int pinyinSlot = newPinyin.TryBuildAndAdd(nameSpan);

                    newNodes.Add(new FileNode
                    {
                        Frn = oldSpan[i].Frn,
                        ParentSlot = oldSpan[i].ParentSlot,
                        NameOffset = nameOffset,
                        NameLength = nameLen,
                        PinyinSlot = pinyinSlot,
                        Flags = oldSpan[i].Flags
                    });
                    newMap.Set(oldSpan[i].Frn, newSlot);
                }

                // Remap ParentSlot indices.
                Span<FileNode> compacted = CollectionsMarshal.AsSpan(newNodes);
                for (int i = 1; i < compacted.Length; i++)
                {
                    int oldParent = compacted[i].ParentSlot;
                    compacted[i].ParentSlot = (oldParent >= 0 && oldParent < _nodes.Count && oldToNew[oldParent] >= 0)
                        ? oldToNew[oldParent]
                        : 0;
                }

                _nodes.Clear();
                _nodes.AddRange(newNodes);
                _tombstoneCount = 0;
                _arena = newArena;
                _pinyinPool = newPinyin;
                _frnToSlot = newMap;
                return true;
            }
            finally
            {
                ArrayPool<int>.Shared.Return(oldToNew);
            }
        }
        finally
        {
            _rwLock.ExitWriteLock();
        }
    }

    public SearchResponse Search(
        ParsedQuery query,
        int maxResults,
        SearchFilter filter,
        string? scopePath,
        CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        int cap = Math.Clamp(maxResults, 1, 500);

        _rwLock.EnterReadLock();
        try
        {
            int count = _nodes.Count;
            if (count <= 1)
            {
                return new SearchResponse([], 0, 0);
            }

            Span<FileNode> span = CollectionsMarshal.AsSpan(_nodes);
            Utf8NameArena arena = _arena;
            PinyinPool pinyin = _pinyinPool;

            // Optional scopePath subtree pruning (directory-only scan < 1ms).
            HashSet<int>? allowedParents = null;
            if (!string.IsNullOrWhiteSpace(scopePath))
            {
                if (!TryResolveScopePathLocked(scopePath, span, arena, out int scopeSlot))
                {
                    return new SearchResponse([], 0, Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 3));
                }

                allowedParents = BuildDescendantDirectorySetLocked(scopeSlot, span);
            }

            bool isFilterAll = filter == SearchFilter.All;
            int workerCount = count < 16_384 ? 1 : Math.Min(Environment.ProcessorCount, 8);
            var heaps = new FixedMinHeap[workerCount];
            for (int w = 0; w < workerCount; w++)
            {
                heaps[w] = new FixedMinHeap(cap);
            }

            int totalMatched = 0;
            int totalNodes = count - 1;

            if (workerCount == 1)
            {
                totalMatched = SearchRange(1, count, _nodes, arena, pinyin, query, isFilterAll, filter, allowedParents, heaps[0], cancellationToken);
            }
            else
            {
                Parallel.For(0, workerCount, new ParallelOptions { CancellationToken = cancellationToken }, w =>
                {
                    int startIdx = 1 + (int)((long)totalNodes * w / workerCount);
                    int endIdx = 1 + (int)((long)totalNodes * (w + 1) / workerCount);
                    int localMatches = SearchRange(startIdx, endIdx, _nodes, arena, pinyin, query, isFilterAll, filter, allowedParents, heaps[w], cancellationToken);
                    Interlocked.Add(ref totalMatched, localMatches);
                });
            }

            cancellationToken.ThrowIfCancellationRequested();

            FixedMinHeap globalHeap = heaps[0];
            for (int w = 1; w < workerCount; w++)
            {
                ReadOnlySpan<ScoredSlot> items = heaps[w].AsSpan();
                for (int i = 0; i < items.Length; i++)
                {
                    globalHeap.Push(items[i].Score, items[i].Slot);
                }
            }

            List<ScoredSlot> sorted = new(globalHeap.Count);
            foreach (ScoredSlot item in globalHeap.AsSpan())
            {
                sorted.Add(item);
            }

            sorted.Sort(static (a, b) => b.Score.CompareTo(a.Score));

            ReadOnlySpan<FileNode> finalBacking = CollectionsMarshal.AsSpan(_nodes);
            List<SearchResultDto> results = new(sorted.Count);
            foreach (ScoredSlot hit in sorted)
            {
                ref readonly FileNode node = ref finalBacking[hit.Slot];
                string name = Encoding.UTF8.GetString(arena.GetSpan(node.NameOffset, node.NameLength));
                string parentPath = BuildParentPath(finalBacking, node.ParentSlot, arena);
                int[][] ranges = Utf8Matcher.ComputeUtf16MatchRanges(name, query.KeywordStrings);

                results.Add(new SearchResultDto(
                    name,
                    parentPath,
                    (node.Flags & EntryFlags.IsDirectory) != 0,
                    hit.Score,
                    ranges));
            }

            double elapsed = Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 3);
            return new SearchResponse(results, totalMatched, elapsed);
        }
        finally
        {
            _rwLock.ExitReadLock();
        }
    }

    internal (List<FileNode> Nodes, Utf8NameArena Arena, PinyinPool Pinyin, int Tombstones) ExportSnapshotStateUnsafe()
    {
        return (_nodes, _arena, _pinyinPool, _tombstoneCount);
    }

    public VolumeSnapshotHeader CreateSnapshotHeader()
    {
        _rwLock.EnterReadLock();
        try
        {
            return new VolumeSnapshotHeader(
                DriveLetter,
                VolumeGuid,
                RootFrn,
                UsnJournalId,
                LastUsn,
                _nodes.Count,
                _tombstoneCount);
        }
        finally
        {
            _rwLock.ExitReadLock();
        }
    }

    internal ReaderWriterLockSlim SyncLock => _rwLock;

    private static int SearchRange(
        int startIdx,
        int endIdx,
        List<FileNode> nodesList,
        Utf8NameArena arena,
        PinyinPool pinyin,
        ParsedQuery query,
        bool isFilterAll,
        SearchFilter filter,
        HashSet<int>? allowedParents,
        FixedMinHeap heap,
        CancellationToken cancellationToken)
    {
        ReadOnlySpan<FileNode> backing = CollectionsMarshal.AsSpan(nodesList);
        int localMatches = 0;

        for (int i = startIdx; i < endIdx; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ref readonly FileNode node = ref backing[i];
            if ((node.Flags & (EntryFlags.IsDeleted | EntryFlags.IsExcluded)) != 0)
            {
                continue;
            }

            if (filter == SearchFilter.File && (node.Flags & EntryFlags.IsDirectory) != 0) continue;
            if (filter == SearchFilter.Folder && (node.Flags & EntryFlags.IsDirectory) == 0) continue;

            if (allowedParents is not null && !allowedParents.Contains(node.ParentSlot))
            {
                continue;
            }

            if (query.PathSegmentsUtf8.Length > 0 &&
                !Utf8Matcher.MatchesPathSegments(query.PathSegmentsUtf8, backing, i, arena))
            {
                continue;
            }

            ReadOnlySpan<byte> nameUtf8 = arena.GetSpan(node.NameOffset, node.NameLength);
            if (Utf8Matcher.TryScore(nameUtf8, in node, pinyin, query, isFilterAll, out int score))
            {
                score -= ComputeDepthFast(backing, i) * 5;
                localMatches++;
                heap.Push(score, i);
            }
        }

        return localMatches;
    }

    private bool IsExcludedRootName(int slot, Span<FileNode> span)
    {
        string name = Encoding.UTF8.GetString(_arena.GetSpan(span[slot].NameOffset, span[slot].NameLength));
        return _excludedRootNames.Contains(name);
    }

    private bool TryResolveScopePathLocked(string scopePath, Span<FileNode> span, Utf8NameArena arena, out int scopeSlot)
    {
        scopeSlot = -1;
        string trimmed = scopePath.Trim().TrimEnd('\\', '/');
        if (trimmed.Length == 2 && trimmed[1] == ':' && string.Equals(trimmed, DriveLetter, StringComparison.OrdinalIgnoreCase))
        {
            scopeSlot = 0;
            return true;
        }

        if (!trimmed.StartsWith(DriveLetter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string relative = trimmed.Length > 2 ? trimmed[2..].TrimStart('\\', '/') : string.Empty;
        if (relative.Length == 0)
        {
            scopeSlot = 0;
            return true;
        }

        string[] segments = relative.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        int currentParent = 0;

        foreach (string seg in segments)
        {
            byte[] segUtf8 = Encoding.UTF8.GetBytes(seg);
            int found = -1;
            for (int i = 1; i < span.Length; i++)
            {
                if ((span[i].Flags & EntryFlags.IsDeleted) != 0) continue;
                if ((span[i].Flags & EntryFlags.IsDirectory) == 0) continue;
                if (span[i].ParentSlot != currentParent) continue;

                if (Utf8Matcher.EqualsIgnoreAsciiCase(arena.GetSpan(span[i].NameOffset, span[i].NameLength), segUtf8))
                {
                    found = i;
                    break;
                }
            }

            if (found < 0)
            {
                return false;
            }

            currentParent = found;
        }

        scopeSlot = currentParent;
        return true;
    }

    private static HashSet<int> BuildDescendantDirectorySetLocked(int scopeSlot, Span<FileNode> span)
    {
        var allowed = new HashSet<int> { scopeSlot };
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 1; i < span.Length; i++)
            {
                if ((span[i].Flags & (EntryFlags.IsDirectory | EntryFlags.IsDeleted)) != EntryFlags.IsDirectory)
                {
                    continue;
                }

                if (allowed.Contains(span[i].ParentSlot) && allowed.Add(i))
                {
                    changed = true;
                }
            }
        }

        return allowed;
    }

    private string BuildParentPath(ReadOnlySpan<FileNode> nodes, int parentSlot, Utf8NameArena arena)
    {
        if (parentSlot <= 0)
        {
            return DriveLetter + "\\";
        }

        int[] chain = ArrayPool<int>.Shared.Rent(64);
        int count = 0;
        try
        {
            int cur = parentSlot;
            while (cur > 0 && count < chain.Length)
            {
                chain[count++] = cur;
                cur = nodes[cur].ParentSlot;
            }

            var sb = new StringBuilder(DriveLetter, 128);
            for (int i = count - 1; i >= 0; i--)
            {
                sb.Append('\\');
                ReadOnlySpan<byte> seg = arena.GetSpan(nodes[chain[i]].NameOffset, nodes[chain[i]].NameLength);
                sb.Append(Encoding.UTF8.GetString(seg));
            }

            return sb.ToString();
        }
        finally
        {
            ArrayPool<int>.Shared.Return(chain);
        }
    }

    private static int ComputeDepthFast(ReadOnlySpan<FileNode> nodes, int slot)
    {
        int depth = 0;
        int cur = nodes[slot].ParentSlot;
        while (cur > 0 && depth < 32)
        {
            depth++;
            cur = nodes[cur].ParentSlot;
        }

        return depth;
    }

    private static string NormalizeDriveLetter(string drive)
    {
        string d = drive.Trim().TrimEnd('\\', '/');
        if (d.Length == 1) d += ":";
        return d.ToUpperInvariant();
    }

    public void Dispose()
    {
        _rwLock.Dispose();
    }
}

public readonly record struct VolumeSnapshotHeader(
    string DriveLetter,
    Guid VolumeGuid,
    ulong RootFrn,
    ulong UsnJournalId,
    long LastUsn,
    int NodeCount,
    int TombstoneCount);
