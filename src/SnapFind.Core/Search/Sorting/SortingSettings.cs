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

public enum FilePriority { High, Normal, Low }

public sealed record PriorityRule(FilePriority Priority, string Pattern, bool IsRegex = false);

/// <summary>
/// User-configurable result ordering: category, file priority, then global multi-key rules.
/// </summary>
public sealed record SortingSettings
{
    public static IReadOnlyList<ResultCategory> DefaultCategoryPriority { get; } =
        [ResultCategory.Application, ResultCategory.Folder];

    public static IReadOnlyList<PriorityRule> DefaultPriorityRules { get; } =
    [
        new(FilePriority.Normal, @"%USERPROFILE%\AppData\Roaming\Microsoft\Internet Explorer"),
        new(FilePriority.Normal, @"%USERPROFILE%\AppData\Roaming\Microsoft\Windows"),
        new(FilePriority.Normal, @"%ProgramData%\Microsoft\Windows\Start Menu"),
        new(FilePriority.Low, @"%SystemDrive%\Windows.old"),
        new(FilePriority.Low, @"%SystemDrive%\$WINDOWS.~BT"),
        new(FilePriority.Low, @"%SystemDrive%\$Windows.~WS"),
        new(FilePriority.Low, "%ProgramData%"),
        new(FilePriority.Low, "%SystemRoot%"),
        new(FilePriority.Low, @"%USERPROFILE%\AppData"),
        new(FilePriority.Low, "%ProgramW6432%"),
        new(FilePriority.Low, "%ProgramFiles(x86)%"),
        new(FilePriority.Low, @"^\.", true),
        new(FilePriority.Low, "^~", true),
        new(FilePriority.Low, PriorityRuleSet.ExtensionlessFiles, true),
        new(FilePriority.Low, "^node_modules$", true),
        new(FilePriority.Low, @"^\$", true)
    ];

    public static IReadOnlyList<SortRule> DefaultGlobalRules { get; } = [SortRule.Create(SortCriterion.SmartScore)];

    /// <summary>Types listed here are shown first, in this order. Unlisted types follow, mixed together.</summary>
    public IReadOnlyList<ResultCategory> CategoryPriority { get; init; } = DefaultCategoryPriority;

    public IReadOnlyList<PriorityRule> PriorityRules { get; init; } = DefaultPriorityRules;
    public bool DeprioritizeHiddenAndSystem { get; init; } = true;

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
        foreach (ResultCategory category in CategoryPriority ?? DefaultCategoryPriority)
        {
            if (Enum.IsDefined(category) && !categories.Contains(category))
            {
                categories.Add(category);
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

        return this with
        {
            CategoryPriority = categories,
            PriorityRules = PriorityRuleSet.For(PriorityRules ?? DefaultPriorityRules).Normalized,
            GlobalRules = rules
        };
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
