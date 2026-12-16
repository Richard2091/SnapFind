using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using SnapFind.Protocol;

namespace SnapFind.Core.Search.Sorting;

/// <summary>Resolve folders and compile name expressions once per immutable settings list.</summary>
internal sealed class PriorityRuleSet
{
    internal const string ExtensionlessFiles = "^[^.]+$";

    private static readonly ConditionalWeakTable<IReadOnlyList<PriorityRule>, PriorityRuleSet> Cache = new();
    private readonly List<(string Path, FilePriority Priority)> _directories = [];
    private readonly List<(Regex Regex, FilePriority Priority, bool FilesOnly)> _names = [];

    public static PriorityRuleSet For(IReadOnlyList<PriorityRule> rules)
        => Cache.GetValue(rules, static list => new PriorityRuleSet(list));

    public IReadOnlyList<PriorityRule> Normalized { get; }

    private PriorityRuleSet(IReadOnlyList<PriorityRule> rules)
    {
        var cleaned = new List<PriorityRule>(rules.Count);
        var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expressions = new HashSet<string>(StringComparer.Ordinal);
        foreach (PriorityRule? rule in rules)
        {
            if (rule is null || !Enum.IsDefined(rule.Priority) ||
                !new FileRule(rule.Pattern, rule.IsRegex).TryNormalize(out FileRule normalized)) continue;

            if (rule.IsRegex)
            {
                if (!expressions.Add(normalized.Pattern)) continue;
                _names.Add((normalized.CreateRegex(), rule.Priority, normalized.Pattern == ExtensionlessFiles));
            }
            else
            {
                if (!directories.Add(normalized.Pattern)) continue;
                _directories.Add((normalized.Pattern, rule.Priority));
            }
            // Keep environment variables in the user's settings for portability.
            cleaned.Add(rule);
        }

        Normalized = cleaned.Count == rules.Count ? rules : cleaned;
        _directories.Sort(static (a, b) => b.Path.Length.CompareTo(a.Path.Length));
        _names.Sort(static (a, b) => a.Priority.CompareTo(b.Priority));
    }

    public FilePriority Resolve(UnifiedSearchItem item, bool deprioritizeHiddenAndSystem)
    {
        if (deprioritizeHiddenAndSystem && item.IsHiddenOrSystem) return FilePriority.Low;

        // A more specific directory (e.g. the Start Menu under ProgramData) overrides its parents.
        string path = item.ItemKey.Replace('/', '\\');
        foreach ((string folder, FilePriority priority) in _directories)
        {
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) &&
                (path.Length == folder.Length || folder.EndsWith('\\') || path[folder.Length] == '\\'))
                return priority;
        }

        foreach ((Regex regex, FilePriority priority, bool filesOnly) in _names)
        {
            if (filesOnly && (item.IsDir || item.SourceKind == "app")) continue;
            if (regex.IsMatch(item.Title)) return priority;
        }

        return FilePriority.Normal;
    }
}
