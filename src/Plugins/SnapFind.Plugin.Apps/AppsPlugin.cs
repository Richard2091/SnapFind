using SnapFind.Engine.Pinyin;
using SnapFind.PluginSdk;

namespace SnapFind.Plugins.Apps;

public sealed class AppsPlugin : ISnapFindPlugin
{
    private const double PinyinPrefixScore = 800;
    private const double PinyinContainsScore = 480;

    private readonly record struct AppEntry(string Name, string FullPath, string Acronym, PinyinNameMatcher? Pinyin)
    {
        public static AppEntry Create(string name, string fullPath) =>
            new(name, fullPath, BuildAcronym(name), PinyinNameMatcher.TryCreate(name));
    }

    private volatile IReadOnlyList<AppEntry> _apps = [];

    public PluginMetadata Metadata { get; } = new("snapfind.apps", "Applications", new Version(1, 0, 0), [], Priority: 90);

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            List<AppEntry> discovered = [];
            HashSet<string> seenNames = new(StringComparer.OrdinalIgnoreCase);

            string[] roots =
            [
                Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
                Environment.GetFolderPath(Environment.SpecialFolder.Programs)
            ];

            foreach (string root in roots)
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                {
                    continue;
                }

                try
                {
                    foreach (string file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
                    {
                        if (cancellationToken.IsCancellationRequested) break;
                        string ext = Path.GetExtension(file);
                        if (!string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".appref-ms", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        string name = Path.GetFileNameWithoutExtension(file);
                        if (string.IsNullOrWhiteSpace(name) ||
                            name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("卸载", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (seenNames.Add(name))
                        {
                            discovered.Add(AppEntry.Create(name, file));
                        }
                    }
                }
                catch
                {
                    // Skip restricted folders gracefully.
                }
            }

            _apps = discovered;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string q = query.QueryText.Trim();
        if (string.IsNullOrEmpty(q) || q.StartsWith('=') || q.StartsWith('>'))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        IReadOnlyList<AppEntry> snapshot = _apps;
        List<SearchResultItem> hits = [];

        foreach (AppEntry app in snapshot)
        {
            double score = 0;
            if (string.Equals(app.Name, q, StringComparison.OrdinalIgnoreCase))
            {
                score = 1150;
            }
            else if (app.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            {
                score = 860;
            }
            else if (app.Acronym.Length >= 2 && app.Acronym.StartsWith(q, StringComparison.OrdinalIgnoreCase))
            {
                score = 720;
            }
            else if (app.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                score = 520;
            }

            // Pinyin: "weixin" / "wx" / "wxin" -> 微信.
            if (score < PinyinPrefixScore && app.Pinyin is { } pinyin)
            {
                score = pinyin.Match(q) switch
                {
                    PinyinMatchKind.Prefix => PinyinPrefixScore,
                    PinyinMatchKind.Contains => Math.Max(score, PinyinContainsScore),
                    _ => score,
                };
            }

            if (score > 0)
            {
                hits.Add(new SearchResultItem(
                    ItemKey: app.FullPath,
                    Title: app.Name,
                    Subtitle: $"应用 · {app.FullPath}",
                    BaseScore: score,
                    IconKey: "app"));
            }
        }

        hits.Sort(static (a, b) => b.BaseScore.CompareTo(a.BaseScore));
        if (hits.Count > 12)
        {
            hits.RemoveRange(12, hits.Count - 12);
        }

        return Task.FromResult<IReadOnlyList<SearchResultItem>>(hits);
    }

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ContextAction>>([new("open", "启动应用", "Enter")]);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Test seam: replaces Start Menu discovery with an explicit (name, path) list.</summary>
    internal void SetAppsForTesting(IEnumerable<(string Name, string FullPath)> apps) =>
        _apps = [.. apps.Select(static a => AppEntry.Create(a.Name, a.FullPath))];

    private static string BuildAcronym(string name)
    {
        Span<char> buf = stackalloc char[Math.Min(16, name.Length)];
        int len = 0;
        for (int i = 0; i < name.Length && len < buf.Length; i++)
        {
            char c = name[i];
            if (i == 0 || char.IsUpper(c) || name[i - 1] is ' ' or '-' or '_')
            {
                if (char.IsLetterOrDigit(c))
                {
                    buf[len++] = char.ToLowerInvariant(c);
                }
            }
        }

        return new string(buf[..len]);
    }
}
