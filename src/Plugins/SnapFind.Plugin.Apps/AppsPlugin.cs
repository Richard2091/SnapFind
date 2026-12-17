using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SnapFind.Engine.Pinyin;
using SnapFind.PluginSdk;
using SnapFind.Protocol;

namespace SnapFind.Plugins.Apps;

public sealed class AppsPlugin : ISnapFindPlugin
{
    public const string AppsFolderPrefix = @"shell:AppsFolder\";
    private const double PinyinPrefixScore = 800;
    private const double PinyinContainsScore = 480;

    private readonly record struct AppEntry(string Name, string FullPath, (int Start, PinyinNameMatcher Matcher)[] PinyinWords)
    {
        public static AppEntry Create(string name, string fullPath)
        {
            // Keep pinyin search within the same word boundaries as literal abbreviations.
            List<(int, PinyinNameMatcher)> words = [];
            int start = 0;
            for (int i = 1; i <= name.Length; i++)
            {
                if (i < name.Length && !FuzzyMatch.IsWordStart(name, i)) continue;
                if (name[start] > 127 && PinyinNameMatcher.TryCreate(name[start..i]) is { } matcher)
                    words.Add((start, matcher));
                start = i;
            }
            return new(name, fullPath, [.. words]);
        }

        public double ScorePinyin(string term)
        {
            foreach (var (start, matcher) in PinyinWords)
            {
                var kind = matcher.Match(term);
                if (kind != PinyinMatchKind.None)
                    return start == 0 && kind == PinyinMatchKind.Prefix ? PinyinPrefixScore : PinyinContainsScore;
            }
            return 0;
        }
    }

    private volatile IReadOnlyList<AppEntry> _apps = [];

    public Func<string, bool> IsCommandQuery { get; init; } = static q => q.StartsWith('=') || q.StartsWith('>');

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

            _apps = discovered.ToArray();
            if (OperatingSystem.IsWindows())
            {
                AddPackagedApps(discovered, seenNames, cancellationToken);
                _apps = discovered;
            }
        }, cancellationToken);
    }

    // Store apps typically have no .lnk. AppsFolder exposes their localized display
    // names and AppUserModelIDs without traversing WindowsApps or starting PowerShell.
    [SupportedOSPlatform("windows")]
    private static void AddPackagedApps(List<AppEntry> discovered, HashSet<string> seenNames, CancellationToken ct)
    {
        object? shell = null, folder = null, items = null;
        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null || (shell = Activator.CreateInstance(shellType)) is null) return;
            folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
            if (folder is null) return;
            items = ((dynamic)folder).Items();
            int count = ((dynamic)items).Count;
            for (int i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                object? item = null;
                try
                {
                    item = ((dynamic)items).Item(i);
                    if (item is null) continue;
                    string? id = ((dynamic)item).Path;
                    if (!IsPackagedAppId(id)) continue;
                    string? name = ((dynamic)item).Name;
                    if (!string.IsNullOrWhiteSpace(name) && seenNames.Add(name))
                        discovered.Add(AppEntry.Create(name, AppsFolderPrefix + id));
                }
                catch (COMException) { /* An app may disappear while the list is being enumerated. */ }
                finally { Release(item); }
            }
        }
        catch (COMException) { /* The regular Start Menu catalog is still usable. */ }
        finally
        {
            Release(items);
            Release(folder);
            Release(shell);
        }

        static void Release(object? value)
        {
            if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }

    internal static bool IsPackagedAppId(string? id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        int separator = id.IndexOf('!');
        return separator > 0 && separator < id.Length - 1 && id.AsSpan(0, separator).Contains('_') &&
               separator == id.LastIndexOf('!') &&
               id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or '!');
    }

    public static bool IsPackagedApp(string key) =>
        key.StartsWith(AppsFolderPrefix, StringComparison.OrdinalIgnoreCase) && IsPackagedAppId(key[AppsFolderPrefix.Length..]);

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string q = query.QueryText.Trim();
        if (string.IsNullOrEmpty(q) || IsCommandQuery(q))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        IReadOnlyList<AppEntry> snapshot = _apps;
        string[] terms = q.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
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
            else if (app.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                score = 520;
            }
            else if (FuzzyMatch.IsMatch(app.Name, q))
            {
                score = 350;
            }

            // Pinyin: "weixin" / "wx" / "wxin" -> 微信.
            if (score < PinyinPrefixScore && app.PinyinWords.Length != 0)
            {
                if (terms.Length == 1) score = Math.Max(score, app.ScorePinyin(q));
                else if (score == 0)
                {
                    score = 350;
                    foreach (string term in terms)
                    {
                        if (FuzzyMatch.IsMatch(app.Name, term) || app.ScorePinyin(term) > 0) continue;
                        score = 0;
                        break;
                    }
                }
            }

            if (score > 0)
            {
                hits.Add(new SearchResultItem(
                    ItemKey: app.FullPath,
                    Title: app.Name,
                    Subtitle: IsPackagedApp(app.FullPath) ? "Windows 应用" : $"应用 · {app.FullPath}",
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
}
