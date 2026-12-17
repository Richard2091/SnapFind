using System.Diagnostics;
using SnapFind.Protocol;
using SnapFind.Engine.Storage;

namespace SnapFind.Engine;

/// <summary>
/// M0 deterministic mock index engine supporting cooperative cancellation, Chinese/pinyin samples, and status reporting.
/// Replaced by real NTFS USN + Utf8NameArena engine in M1.
/// </summary>
public sealed class MockIndexEngine : IIndexEngine
{
    private readonly record struct MockEntry(string Name, string ParentPath, bool IsDir, string[] PinyinAliases, int BaseScore);

    private static readonly MockEntry[] SeedEntries =
    [
        new("README.md", @"D:\Work\SnapFind", false, ["readme"], 950),
        new("architecture.md", @"D:\Work\SnapFind\docs", false, ["architecture", "jg"], 880),
        new("电影素材_2026", @"E:\Assets\Movies", true, ["dy", "dianying", "电影"], 900),
        new("订阅清单.xlsx", @"C:\Users\Richard\Documents", false, ["dy", "dingyue", "订阅"], 760),
        new("张三简历_2026.docx", @"D:\Work\HR\Candidates", false, ["zs", "zhangsan", "张三"], 850),
        new("知识库归档", @"D:\Notes\Knowledge", true, ["zs", "zhishiku", "知识库"], 790),
        new("SnapFind.sln", @"D:\Work\SnapFind", false, ["snapfind", "sf"], 920),
        new("QuickSwitch.cs", @"D:\Work\SnapFind\src\SnapFind.Platform.Win32", false, ["qs", "quickswitch"], 840)
    ];

    private readonly TimeSpan _simulatedDelay;
    private int _wasCanceled;

    public MockIndexEngine(TimeSpan? simulatedDelay = null)
    {
        _simulatedDelay = simulatedDelay ?? TimeSpan.Zero;
    }

    public bool LastSearchWasCanceled => Volatile.Read(ref _wasCanceled) == 1;

    public async Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Interlocked.Exchange(ref _wasCanceled, 0);
        long start = Stopwatch.GetTimestamp();

        try
        {
            if (_simulatedDelay > TimeSpan.Zero)
            {
                await Task.Delay(_simulatedDelay, cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            string query = request.Query.Trim();
            int maxResults = Math.Clamp(request.MaxResults, 1, 500);
            List<SearchResultDto> matches = [];

            foreach (MockEntry entry in SeedEntries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (request.Filter == SearchFilter.File && entry.IsDir) continue;
                if (request.Filter == SearchFilter.Folder && !entry.IsDir) continue;

                if (!string.IsNullOrEmpty(request.ScopePath) &&
                    !VolumeIndex.IsUnderScope(entry.ParentPath, request.ScopePath.Replace('/', '\\').TrimEnd('\\')))
                {
                    continue;
                }

                if (request.Advanced is { } advanced)
                {
                    if (entry.IsDir || request.ExcludeParent?.Invoke(entry.ParentPath) == true) continue;
                    if (advanced.Extensions is { Length: > 0 } extensions &&
                        !extensions.Any(ext => ext != null && entry.Name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))) continue;
                    // Mock records have no disk metadata. Never claim an unverified match.
                    if (advanced.MinBytes.HasValue || advanced.MaxBytes.HasValue ||
                        advanced.ModifiedFromUtcTicks.HasValue || advanced.ModifiedBeforeUtcTicks.HasValue) continue;
                }

                if (string.IsNullOrEmpty(query))
                {
                    matches.Add(new SearchResultDto(entry.Name, entry.ParentPath, entry.IsDir, entry.BaseScore, []));
                    continue;
                }

                int nameIdx = entry.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                bool aliasHit = entry.PinyinAliases.Any(a =>
                    a.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    query.Contains(a, StringComparison.OrdinalIgnoreCase));

                int[][] ranges = FuzzyMatch.Find(entry.Name, query);
                if (ranges.Length > 0 || aliasHit)
                {
                    int bonus = nameIdx == 0 ? 100 : nameIdx < 0 && !aliasHit ? -250 : 0;
                    matches.Add(new SearchResultDto(entry.Name, entry.ParentPath, entry.IsDir, entry.BaseScore + bonus, ranges));
                }
            }

            matches.Sort(static (a, b) => b.BaseScore.CompareTo(a.BaseScore));
            int total = matches.Count;
            if (matches.Count > maxResults)
            {
                matches.RemoveRange(maxResults, matches.Count - maxResults);
            }

            double elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return new SearchResponse(matches, total, Math.Round(elapsedMs, 3));
        }
        catch (OperationCanceledException)
        {
            Interlocked.Exchange(ref _wasCanceled, 1);
            throw;
        }
    }

    public StatusResponse GetStatus(string? serviceMode = null)
    {
        VolumeStatusDto[] volumes =
        [
            new("C:", VolumeState.Watching, 4, false, 1.2),
            new("D:", VolumeState.Watching, 3, false, 0.9),
            new("E:", VolumeState.Watching, 1, false, 0.4)
        ];

        return new StatusResponse(
            Volumes: volumes,
            TotalEntries: SeedEntries.Length,
            WorkingSetBytes: Environment.WorkingSet,
            ServiceMode: serviceMode ?? "Mock");
    }

    public Task<ReindexResponse> TriggerReindexAsync(string? driveLetter, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string target = string.IsNullOrWhiteSpace(driveLetter) ? "all NTFS volumes" : driveLetter.Trim();
        return Task.FromResult(new ReindexResponse(true, $"Mock reindex completed for {target}."));
    }
}
