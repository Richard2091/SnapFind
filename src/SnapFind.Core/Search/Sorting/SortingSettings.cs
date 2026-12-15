namespace SnapFind.Core.Search.Sorting;

/// <summary>
/// Result types that can be pinned into the user's type-priority list.
/// File sub-types (Document, Image, ...) are more specific than <see cref="File"/>:
/// a result is ranked by its most specific type present in the list.
/// </summary>
public enum ResultCategory
{
    Application,
    Folder,
    File,
    Document,
    Image,
    Video,
    Audio,
    Archive,
    Executable,
    Code
}

/// <summary>
/// Global sort keys, compared in the user's priority order (lexicographic multi-key sort).
/// </summary>
public enum SortCriterion
{
    /// <summary>SnapFind's default blended score: match quality + Frecency boost.</summary>
    SmartScore,

    /// <summary>Literal match tier: exact › prefix › contains › pinyin/fuzzy.</summary>
    MatchQuality,

    /// <summary>Times the item was launched through SnapFind.</summary>
    UsageFrequency,

    /// <summary>Last time the item was launched through SnapFind.</summary>
    RecentlyUsed,

    /// <summary>File-system last-write time.</summary>
    ModifiedTime,

    /// <summary>Natural (numeric-aware) name order.</summary>
    Name,

    /// <summary>Directory nesting depth of the item path.</summary>
    PathDepth
}

public enum SortDirection
{
    Descending,
    Ascending
}

public sealed record SortRule(SortCriterion Criterion, SortDirection Direction)
{
    public static SortRule Create(SortCriterion criterion) => new(criterion, SortCatalog.GetDefaultDirection(criterion));
}

/// <summary>
/// User-configurable result ordering: an optional type-priority list followed by global multi-key rules.
/// </summary>
public sealed record SortingSettings
{
    public static IReadOnlyList<SortRule> DefaultGlobalRules { get; } = [SortRule.Create(SortCriterion.SmartScore)];

    /// <summary>Types listed here are shown first, in this order. Unlisted types follow, mixed together.</summary>
    public IReadOnlyList<ResultCategory> CategoryPriority { get; init; } = [];

    /// <summary>Applied inside every type group and to all unlisted types, top rule first.</summary>
    public IReadOnlyList<SortRule> GlobalRules { get; init; } = DefaultGlobalRules;

    public bool UsesCriterion(SortCriterion criterion)
    {
        foreach (SortRule rule in GlobalRules)
        {
            if (rule.Criterion == criterion) return true;
        }

        return false;
    }

    public SortingSettings Normalize()
    {
        List<ResultCategory> categories = [];
        if (CategoryPriority is not null)
        {
            foreach (ResultCategory category in CategoryPriority)
            {
                if (Enum.IsDefined(category) && !categories.Contains(category))
                {
                    categories.Add(category);
                }
            }
        }

        IReadOnlyList<SortRule> rules;
        if (GlobalRules is null)
        {
            rules = DefaultGlobalRules;
        }
        else
        {
            List<SortRule> cleaned = [];
            foreach (SortRule? rule in GlobalRules)
            {
                if (rule is null || !Enum.IsDefined(rule.Criterion) || cleaned.Exists(r => r.Criterion == rule.Criterion))
                {
                    continue;
                }

                bool directionValid = Enum.IsDefined(rule.Direction) && SortCatalog.IsReversible(rule.Criterion);
                cleaned.Add(directionValid ? rule : SortRule.Create(rule.Criterion));
            }

            rules = cleaned;
        }

        return this with { CategoryPriority = categories, GlobalRules = rules };
    }
}

/// <summary>
/// Static metadata about criteria and categories shared by the sorter and the settings UI.
/// </summary>
public static class SortCatalog
{
    public static IReadOnlyList<ResultCategory> AllCategories { get; } = Enum.GetValues<ResultCategory>();
    public static IReadOnlyList<SortCriterion> AllCriteria { get; } = Enum.GetValues<SortCriterion>();

    public static SortDirection GetDefaultDirection(SortCriterion criterion) => criterion switch
    {
        SortCriterion.Name => SortDirection.Ascending,
        SortCriterion.PathDepth => SortDirection.Ascending,
        _ => SortDirection.Descending
    };

    /// <summary>Score-like criteria only make sense "best first", so their direction is fixed.</summary>
    public static bool IsReversible(SortCriterion criterion)
        => criterion is not (SortCriterion.SmartScore or SortCriterion.MatchQuality);

    public static bool IsFileSubtype(ResultCategory category) => category is
        ResultCategory.Document or
        ResultCategory.Image or
        ResultCategory.Video or
        ResultCategory.Audio or
        ResultCategory.Archive or
        ResultCategory.Executable or
        ResultCategory.Code;
}
