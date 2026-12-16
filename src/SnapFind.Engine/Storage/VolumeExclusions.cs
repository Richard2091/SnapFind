using System.Text.RegularExpressions;
using SnapFind.Protocol;

namespace SnapFind.Engine.Storage;

/// <summary>
/// Only directories on the way to an excluded path need a prefix entry. Matching a child
/// compares one path segment and never constructs a full path for an indexed file.
/// </summary>
internal sealed class VolumeExclusions
{
    private sealed class Folder
    {
        public readonly Dictionary<string, Folder> Children = new(StringComparer.OrdinalIgnoreCase);
        public bool Excluded;
    }

    private readonly Folder _root = new();
    private readonly Dictionary<int, Folder> _prefixes = [];
    private readonly List<Regex> _names = [];

    public VolumeExclusions(string drive, IReadOnlyList<FileRule> rules)
    {
        Rules = [.. rules];
        string rootPath = drive + "\\";
        foreach (FileRule rule in Rules)
        {
            if (rule.IsRegex)
            {
                _names.Add(rule.CreateRegex());
                continue;
            }

            if (!rule.Pattern.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase)) continue;

            Folder current = _root;
            foreach (string part in rule.Pattern[rootPath.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!current.Children.TryGetValue(part, out Folder? next))
                {
                    next = new Folder();
                    current.Children.Add(part, next);
                }

                current = next;
            }

            current.Excluded = true;
        }
    }

    public FileRule[] Rules { get; }
    public bool HasNameRules => _names.Count != 0;

    public bool MatchesName(ReadOnlySpan<char> name)
    {
        foreach (Regex expression in _names)
        {
            if (expression.IsMatch(name)) return true;
        }

        return false;
    }

    public bool ResetPrefixes()
    {
        _prefixes.Clear();
        if (_root.Children.Count > 0) _prefixes.Add(0, _root);
        return _root.Excluded;
    }

    public bool HasPrefix(int slot) => _prefixes.ContainsKey(slot);

    public void RemovePrefix(int slot) => _prefixes.Remove(slot);

    // Moving a prefix can change a descendant's exact path match without changing this
    // directory's own visibility (e.g. renaming D:\Temp to D:\Work with D:\Work\Logs excluded).
    public bool MatchFolder(int slot, int parent, ReadOnlySpan<char> name, out bool prefixChanged)
    {
        _prefixes.Remove(slot, out Folder? previous);
        Folder? current = null;
        if (_prefixes.TryGetValue(parent, out Folder? folder))
        {
            folder.Children.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out current);
        }

        if (current is not null) _prefixes[slot] = current;
        prefixChanged = previous != current;
        return current?.Excluded ?? false;
    }
}
