using System.Globalization;
using SnapFind.Core.Frecency;
using SnapFind.Core.Metadata;

namespace SnapFind.Core.Search.Sorting;

/// <summary>
/// Orders unified hits by category, then file priority, then global rules in priority order,
/// then a deterministic tiebreak (smart score › name › key). Unlisted types share one group after all listed ones.
/// </summary>
public sealed class SearchResultSorter
{
    private static readonly StringComparer NameComparer = CreateNaturalComparer();

    private readonly FrecencyStore? _frecency;
    private readonly FileTimestampCache? _timestamps;

    public SearchResultSorter(FrecencyStore? frecency = null, FileTimestampCache? timestamps = null)
    {
        _frecency = frecency;
        _timestamps = timestamps;
    }

    public List<UnifiedSearchItem> Sort(
        IEnumerable<UnifiedSearchItem> items,
        SortingSettings settings,
        string query,
        int maxResults = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(settings);

        IReadOnlyList<SortRule> rules = settings.GlobalRules;
        PriorityRuleSet priorities = PriorityRuleSet.For(settings.PriorityRules);
        QueryTokens tokens = QueryTokens.Parse(query);
        bool needsUsage = settings.UsesCriterion(SortCriterion.UsageFrequency) || settings.UsesCriterion(SortCriterion.RecentlyUsed);
        bool needsModified = settings.UsesCriterion(SortCriterion.ModifiedTime);

        List<SortKey> keys = [];
        foreach (UnifiedSearchItem item in items)
        {
            keys.Add(BuildKey(item, settings, priorities, tokens, needsUsage, needsModified));
        }

        keys.Sort((a, b) => Compare(a, b, rules));

        int count = Math.Min(keys.Count, Math.Max(0, maxResults));
        var result = new List<UnifiedSearchItem>(count);
        for (int i = 0; i < count; i++)
        {
            result.Add(keys[i].Item);
        }

        return result;
    }

    /// <summary>Literal match tier: 3 exact, 2 prefix, 1 contains, 0 pinyin/fuzzy/other.</summary>
    public static int ComputeMatchTier(string title, string query) => ComputeMatchTier(title, QueryTokens.Parse(query));

    private SortKey BuildKey(
        UnifiedSearchItem item,
        SortingSettings settings,
        PriorityRuleSet priorities,
        QueryTokens tokens,
        bool needsUsage,
        bool needsModified)
    {
        ResultCategory? category = ResultCategoryClassifier.Classify(item);
        int rank = ResultCategoryClassifier.GetRank(category, settings.CategoryPriority);
        FilePriority priority = category is null ? FilePriority.Normal
            : priorities.Resolve(item, settings.DeprioritizeHiddenAndSystem);

        int launchCount = 0;
        long? lastUsed = null;
        if (needsUsage && _frecency is not null && _frecency.TryGetEntry(item.ItemKey, out FrecencyEntry? entry))
        {
            launchCount = entry.LaunchCount;
            lastUsed = entry.LastUsedUtcTicks;
        }

        long? modified = null;
        if (needsModified && _timestamps is not null && _timestamps.TryGet(item.ItemKey, out long? ticks))
        {
            modified = ticks;
        }

        return new SortKey(
            item,
            rank,
            priority,
            ComputeMatchTier(item.Title, tokens),
            launchCount,
            lastUsed,
            modified,
            ComputePathDepth(item.ItemKey));
    }

    private static int Compare(SortKey a, SortKey b, IReadOnlyList<SortRule> rules)
    {
        int c = a.CategoryRank.CompareTo(b.CategoryRank);
        if (c != 0) return c;

        c = a.Priority.CompareTo(b.Priority);
        if (c != 0) return c;

        foreach (SortRule rule in rules)
        {
            c = CompareBy(a, b, rule);
            if (c != 0) return c;
        }

        c = b.Item.FinalScore.CompareTo(a.Item.FinalScore);
        if (c != 0) return c;

        c = NameComparer.Compare(a.Item.Title, b.Item.Title);
        return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.Item.ItemKey, b.Item.ItemKey);
    }

    private static int CompareBy(SortKey a, SortKey b, SortRule rule)
    {
        bool desc = rule.Direction == SortDirection.Descending;
        int ascending = rule.Criterion switch
        {
            SortCriterion.SmartScore => a.Item.FinalScore.CompareTo(b.Item.FinalScore),
            SortCriterion.MatchQuality => a.MatchTier.CompareTo(b.MatchTier),
            SortCriterion.UsageFrequency => a.LaunchCount.CompareTo(b.LaunchCount),
            SortCriterion.RecentlyUsed => CompareKnownFirst(a.LastUsedTicks, b.LastUsedTicks, desc),
            SortCriterion.ModifiedTime => CompareKnownFirst(a.ModifiedTicks, b.ModifiedTicks, desc),
            SortCriterion.Name => NameComparer.Compare(a.Item.Title, b.Item.Title),
            SortCriterion.PathDepth => a.PathDepth.CompareTo(b.PathDepth),
            _ => 0
        };

        return desc ? -ascending : ascending;
    }

    /// <summary>
    /// Items with no value (never launched / timestamp unknown) always sink below items that have one,
    /// whichever direction is chosen. Returns an "ascending" comparison that the caller may negate.
    /// </summary>
    private static int CompareKnownFirst(long? a, long? b, bool desc)
    {
        if (a.HasValue != b.HasValue)
        {
            int knownFirst = a.HasValue ? -1 : 1;
            return desc ? -knownFirst : knownFirst;
        }

        return a.HasValue ? a.Value.CompareTo(b!.Value) : 0;
    }

    private static int ComputeMatchTier(string title, QueryTokens tokens)
    {
        if (tokens.Keywords.Count == 0 || string.IsNullOrEmpty(title))
        {
            return 0;
        }

        string first = tokens.Keywords[0];
        if (tokens.Keywords.Count == 1)
        {
            if (string.Equals(title, first, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileNameWithoutExtension(title), first, StringComparison.OrdinalIgnoreCase))
            {
                return 3;
            }

            if (title.StartsWith(first, StringComparison.OrdinalIgnoreCase)) return 2;
            return title.Contains(first, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }

        foreach (string kw in tokens.Keywords)
        {
            if (!title.Contains(kw, StringComparison.OrdinalIgnoreCase)) return 0;
        }

        return title.StartsWith(first, StringComparison.OrdinalIgnoreCase) ? 2 : 1;
    }

    private static int ComputePathDepth(string itemKey)
    {
        if (!FrecencyStore.IsLocalFileSystemPath(itemKey)) return 0;

        int depth = 0;
        ReadOnlySpan<char> span = itemKey.AsSpan(3).TrimEnd('\\').TrimEnd('/');
        foreach (char ch in span)
        {
            if (ch is '\\' or '/') depth++;
        }

        return span.IsEmpty ? 0 : depth + 1;
    }

    private static StringComparer CreateNaturalComparer()
    {
        try
        {
            StringComparer natural = StringComparer.Create(
                CultureInfo.CurrentCulture,
                CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
            _ = natural.Compare("file2", "file10");
            return natural;
        }
        catch (ArgumentException)
        {
            return StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        }
        catch (PlatformNotSupportedException)
        {
            return StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        }
    }

    private readonly record struct SortKey(
        UnifiedSearchItem Item,
        int CategoryRank,
        FilePriority Priority,
        int MatchTier,
        int LaunchCount,
        long? LastUsedTicks,
        long? ModifiedTicks,
        int PathDepth);

    private readonly record struct QueryTokens(IReadOnlyList<string> Keywords)
    {
        private static readonly char[] SyntaxChars = ['\\', '/', ':', '*', '?'];

        /// <summary>Keeps plain keywords and drops path/extension/filter syntax the title can't literally contain.</summary>
        public static QueryTokens Parse(string? query)
        {
            if (string.IsNullOrWhiteSpace(query)) return new QueryTokens([]);

            List<string> keywords = [];
            foreach (string raw in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (raw.IndexOfAny(SyntaxChars) >= 0 || raw.StartsWith('.'))
                {
                    continue;
                }

                keywords.Add(raw);
            }

            return new QueryTokens(keywords);
        }
    }
}
