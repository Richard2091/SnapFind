using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using SnapFind.Engine.Search;
using SnapFind.Protocol;

namespace SnapFind.Engine.Storage;

public sealed partial class VolumeIndex
{
    private readonly record struct Candidate(string Name, int Score, bool Hidden);

    // USN records have neither size nor modification time. Capture small batches of
    // matching indexed names and release the index lock before touching the disk.
    public SearchResponse SearchAdvanced(ParsedQuery query, SearchRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var filter = request.Advanced ?? throw new ArgumentException("缺少高级搜索条件。", nameof(request));
        int cap = Math.Clamp(request.MaxResults, 1, 500);
        if (request.Filter == SearchFilter.Folder ||
            query.Drive != null && !query.Drive.Equals(DriveLetter, StringComparison.OrdinalIgnoreCase))
            return new SearchResponse([], 0, 0);

        long start = Stopwatch.GetTimestamp();
        var extensions = (filter.Extensions ?? []).Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => Encoding.UTF8.GetBytes(e.ToLowerInvariant())).ToArray();
        bool readDisk = filter.MinBytes.HasValue || filter.MaxBytes.HasValue ||
            filter.ModifiedFromUtcTicks.HasValue || filter.ModifiedBeforeUtcTicks.HasValue;
        string? scope = request.ScopePath?.Replace('/', '\\').TrimEnd('\\');
        var best = new PriorityQueue<(Candidate Item, string Parent), int>();
        int total = 0;
        int next = 1;
        int limit = int.MaxValue;
        HashSet<int>? allowed = null;
        Utf8NameArena? previousArena = null;
        bool Full() => readDisk && query.IsEmpty && best.Count == cap;
        var checkedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (next < limit && !Full())
        {
            token.ThrowIfCancellationRequested();
            var groups = new Dictionary<int, (string Parent, List<Candidate> Files)>();
            _rwLock.EnterReadLock();
            try
            {
                var nodes = CollectionsMarshal.AsSpan(_nodes);
                // Slot IDs are reassigned by compaction. Don't apply stale scope IDs.
                if (previousArena != null && previousArena != _arena) break;
                if (previousArena == null && !string.IsNullOrEmpty(scope))
                {
                    if (!TryResolveScopePathLocked(scope, nodes, _arena, out int root)) break;
                    allowed = BuildDescendantDirectorySetLocked(root, nodes);
                }
                previousArena = _arena;
                limit = Math.Min(limit, nodes.Length);
                int end = Math.Min(limit, next + 16384);
                for (; next < end; next++)
                {
                    if ((next & 1023) == 0) token.ThrowIfCancellationRequested();
                    ref readonly FileNode node = ref nodes[next];
                    if ((node.Flags & (EntryFlags.IsDeleted | EntryFlags.IsDirectory | EntryFlags.IsExcluded)) != 0 ||
                        allowed != null && !allowed.Contains(node.ParentSlot)) continue;

                    var name = _arena.GetSpan(node.NameOffset, node.NameLength);
                    if (!MatchesExtension(name, extensions)) continue;
                    int leaf = 0;
                    if (query.PathSegmentsUtf8.Length > 0 &&
                        !Utf8Matcher.MatchesPathSegments(query, nodes, next, _arena, _pinyinPool, out leaf)) continue;
                    if (!Utf8Matcher.TryScore(name, node, nodes, _arena, _pinyinPool, query, false, out int score)) continue;
                    score += leaf - ComputeDepthFast(nodes, next) * 5;
                    if (!groups.TryGetValue(node.ParentSlot, out var group))
                    {
                        string parent = BuildParentPath(nodes, node.ParentSlot, _arena);
                        if (request.ExcludeParent?.Invoke(parent) == true ||
                            !string.IsNullOrEmpty(scope) && !IsUnderScope(parent, scope)) continue;
                        group = (parent, []);
                        groups.Add(node.ParentSlot, group);
                    }
                    if (!readDisk)
                    {
                        total++;
                        if (best.Count == cap && best.TryPeek(out _, out int lowest) && lowest >= score) continue;
                    }
                    var candidate = new Candidate(Encoding.UTF8.GetString(name), score, (node.Flags & EntryFlags.IsHiddenOrSystem) != 0);
                    if (readDisk) group.Files.Add(candidate);
                    else
                    {
                        best.Enqueue((candidate, group.Parent), score);
                        if (best.Count > cap) best.Dequeue();
                    }
                }
            }
            finally
            {
                _rwLock.ExitReadLock();
            }

            if (!readDisk) continue;
            foreach (var (parent, files) in groups.Values)
            {
                token.ThrowIfCancellationRequested();
                var hits = MatchingFiles(parent, files, filter, checkedDirs, token);
                foreach (Candidate hit in hits)
                {
                    total++;
                    best.Enqueue((hit, parent), hit.Score);
                    if (best.Count > cap) best.Dequeue();
                    if (Full()) break;
                }
                if (Full()) break;
            }
        }

        var results = new List<SearchResultDto>(best.Count);
        while (best.TryDequeue(out var result, out int score))
        {
            var (item, parent) = result;
            int[][] ranges = query.MatchLeaf ? FuzzyMatch.Find(item.Name, query.PathSegments[^1])
                : Utf8Matcher.ComputeUtf16MatchRanges(item.Name, query.KeywordStrings);
            results.Add(new SearchResultDto(item.Name, parent, false, score, ranges, item.Hidden));
        }
        results.Reverse();
        return new SearchResponse(results, total, Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 3));
    }

    internal static bool IsUnderScope(string parent, string scope) =>
        parent.StartsWith(scope, StringComparison.OrdinalIgnoreCase) &&
        (parent.Length == scope.Length || parent[scope.Length] == '\\');

    private static bool MatchesExtension(ReadOnlySpan<byte> name, byte[][] extensions)
    {
        if (extensions.Length == 0) return true;
        foreach (var extension in extensions)
            if (Utf8Matcher.EndsWithIgnoreAsciiCase(name, extension)) return true;
        return false;
    }

    private static List<Candidate> MatchingFiles(string parent, List<Candidate> files,
        AdvancedSearchFilter filter, HashSet<string> checkedDirs, CancellationToken token)
    {
        List<Candidate> matches = [];
        try
        {
            // Never recurse through junctions. A directory listing provides both
            // fields in one call for dense groups, avoiding a stat per file.
            var directory = new DirectoryInfo(parent);
            if (!IsRegularDirectory(directory, checkedDirs)) return matches;
            if (files.Count < 8)
            {
                foreach (var item in files)
                {
                    token.ThrowIfCancellationRequested();
                    var info = new FileInfo(Path.Combine(parent, item.Name));
                    if (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0 &&
                        MatchesMetadata(info.Length, info.LastWriteTimeUtc.Ticks, filter)) matches.Add(item);
                }
            }
            else
            {
                var byName = new Dictionary<string, Candidate>(StringComparer.Ordinal);
                foreach (var item in files) byName[item.Name] = item;
                var names = new FileSystemEnumerable<string>(parent,
                    static (ref FileSystemEntry e) => e.FileName.ToString(),
                    new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
                {
                    ShouldIncludePredicate = (ref FileSystemEntry e) =>
                    {
                        token.ThrowIfCancellationRequested();
                        return !e.IsDirectory && MatchesMetadata(e.Length, e.LastWriteTimeUtc.UtcTicks, filter);
                    }
                };
                foreach (string name in names)
                {
                    if (byName.TryGetValue(name, out Candidate item)) matches.Add(item);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Entries may disappear or become inaccessible between indexing and search.
        }
        return matches;
    }

    private static bool IsRegularDirectory(DirectoryInfo directory, HashSet<string> checkedDirs)
    {
        if (checkedDirs.Contains(directory.FullName)) return true;
        if (directory.Parent is { } parent && !IsRegularDirectory(parent, checkedDirs)) return false;
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        if (checkedDirs.Count < 8192) checkedDirs.Add(directory.FullName);
        return true;
    }

    private static bool MatchesMetadata(long bytes, long ticks, AdvancedSearchFilter filter) =>
        !(bytes < filter.MinBytes || bytes > filter.MaxBytes ||
          ticks < filter.ModifiedFromUtcTicks || ticks >= filter.ModifiedBeforeUtcTicks);
}
