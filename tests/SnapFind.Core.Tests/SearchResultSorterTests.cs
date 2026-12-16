using SnapFind.Core.Frecency;
using SnapFind.Core.Metadata;
using SnapFind.Core.Search;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Settings;
using SnapFind.PluginSdk;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class SearchResultSorterTests
{
    private static UnifiedSearchItem File(string path, double score)
        => new(path, Path.GetFileName(path), Path.GetDirectoryName(path) ?? string.Empty, false, score, "file", []);

    private static UnifiedSearchItem Folder(string path, double score)
        => new(path, Path.GetFileName(path), Path.GetDirectoryName(path) ?? string.Empty, true, score, "folder", []);

    private static UnifiedSearchItem App(string name, double score)
        => new($@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\{name}.lnk", name, "应用", false, score, "app", []);

    private static string[] Keys(IEnumerable<UnifiedSearchItem> items) => items.Select(i => i.ItemKey).ToArray();

    [Fact]
    public void DefaultSettings_PrioritizeAppsThenFolders_ExplicitEmptyListMixesByScore()
    {
        UnifiedSearchItem low = File(@"D:\a\low.txt", 100);
        UnifiedSearchItem high = File(@"D:\a\high.txt", 900);
        UnifiedSearchItem mid = Folder(@"D:\a\mid", 500);
        UnifiedSearchItem app = App("App", 50);
        UnifiedSearchItem[] hits = [low, high, mid, app];
        var sorter = new SearchResultSorter();

        Assert.Equal(Keys([app, mid, high, low]), Keys(sorter.Sort(hits, new SortingSettings(), "x")));
        var mixed = new SortingSettings { CategoryPriority = [] }.Normalize();
        Assert.Equal(Keys([high, mid, low, app]), Keys(sorter.Sort(hits, mixed, "x")));
    }

    [Fact]
    public void FilePriority_RespectsPathBoundariesAndMoreSpecificOverrides_WithinCategories()
    {
        var sorter = new SearchResultSorter();
        var settings = new SortingSettings
        {
            PriorityRules =
            [
                new(FilePriority.Low, @"D:\cache"),
                new(FilePriority.High, @"d:\cache\work\"),
                new(FilePriority.Normal, @"D:\cache\work\archive")
            ]
        };
        var low = File(@"D:\cache\report.txt", 900);
        var folder = Folder(@"D:\cache\logs", 1);
        var ordinary = File(@"D:\cached\other.txt", 300);
        var archive = File(@"D:\cache\work\archive\old.txt", 400);
        var high = File(@"D:\Cache\Work\report.txt", 2);
        var sorted = sorter.Sort([low, ordinary, high, archive, folder], settings, "");
        Assert.Equal(Keys([folder, high, archive, ordinary, low]), Keys(sorted));

        var reset = settings with { PriorityRules = [] };
        Assert.Equal(Keys([low, high]), Keys(sorter.Sort([high, low], reset, "")));
    }

    [Fact]
    public void DefaultPriorityRules_ExpandVariablesAndTreatExtensionlessFilesSeparatelyFromFolders()
    {
        var settings = new SortingSettings().Normalize();
        var sorter = new SearchResultSorter();
        var normal = File(Environment.ExpandEnvironmentVariables(@"%ProgramData%\Microsoft\Windows\Start Menu\entry.lnk"), 1);
        var low = File(Environment.ExpandEnvironmentVariables(@"%ProgramData%\cache\entry.txt"), 20);
        var noExtension = File(@"D:\sample\LICENSE", 10);
        var dotFile = File(@"D:\sample\.gitignore", 9);
        var directory = Folder(@"D:\sample\project", 1);
        var modules = Folder(@"D:\sample\NODE_MODULES", 5);
        var sorted = sorter.Sort([low, noExtension, dotFile, modules, directory, normal], settings, "");
        Assert.Equal(Keys([directory, modules, normal, low, noExtension, dotFile]), Keys(sorted));
        Assert.Contains(settings.PriorityRules, rule => rule.Pattern == "%ProgramData%");
    }

    [Fact]
    public void NamePriority_MatchesOnlyTheName_IgnoresInvalidRulesAndRespondsToHiddenSwitch()
    {
        var sorter = new SearchResultSorter();
        var settings = new SortingSettings
        {
            PriorityRules =
            [
                new(FilePriority.Low, @"\.tmp$", true),
                new(FilePriority.High, "^report", true),
                new(FilePriority.Normal, "^report", true),
                new(FilePriority.High, @"D:\work"),
                new(FilePriority.Low, @"d:\WORK\"),
                new(FilePriority.Low, "relative-path"),
                new(FilePriority.High, "[", true),
                new((FilePriority)999, ".*", true)
            ]
        }.Normalize();
        Assert.Equal(3, settings.PriorityRules.Count);
        var high = File(@"D:\sample\Report.tmp", 2);
        var middle = File(@"D:\report\unrelated.txt", 8);
        var temporary = File(@"D:\sample\junk.tmp", 9);
        var hidden = File(@"D:\work\private.txt", 10) with { IsHiddenOrSystem = true };
        UnifiedSearchItem[] hits = [temporary, high, middle, hidden];
        Assert.Equal(Keys([high, middle, hidden, temporary]), Keys(sorter.Sort(hits, settings, "")));
        settings = settings with { DeprioritizeHiddenAndSystem = false };
        Assert.Equal(Keys([hidden, high, middle, temporary]), Keys(sorter.Sort(hits, settings, "")));
    }

    [Fact]
    public void CategoryPriority_GroupsListedTypesFirst_AndUnlistedTypesFollowByGlobalRules()
    {
        UnifiedSearchItem file = File(@"D:\docs\report.txt", 2000);
        UnifiedSearchItem folder = Folder(@"D:\Reports", 300);
        UnifiedSearchItem app = App("Report Builder", 200);
        UnifiedSearchItem image = File(@"D:\pics\report.png", 1500);

        var settings = new SortingSettings { CategoryPriority = [ResultCategory.Application, ResultCategory.Folder] };
        List<UnifiedSearchItem> sorted = new SearchResultSorter().Sort([file, folder, app, image], settings, "report");

        // App › Folder › (unlisted: file + image mixed, ordered by smart score)
        Assert.Equal(Keys([app, folder, file, image]), Keys(sorted));
    }

    [Fact]
    public void FileSubtypes_UseMostSpecificListedType_AndFallBackToGenericFile()
    {
        UnifiedSearchItem pdf = File(@"D:\x\spec.pdf", 100);
        UnifiedSearchItem png = File(@"D:\x\spec.png", 900);
        UnifiedSearchItem unknown = File(@"D:\x\spec.zzz", 800);
        UnifiedSearchItem folder = Folder(@"D:\x\spec", 1000);

        var settings = new SortingSettings { CategoryPriority = [ResultCategory.Document, ResultCategory.File] };
        List<UnifiedSearchItem> sorted = new SearchResultSorter().Sort([pdf, png, unknown, folder], settings, "spec");

        // Document first; png/zzz fall back to "File"; folder is unlisted and goes last.
        Assert.Equal(Keys([pdf, png, unknown, folder]), Keys(sorted));
    }

    [Fact]
    public async Task GlobalRules_AreAppliedInPriorityOrder_WithFrecencyStats()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Sort_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await using var frecency = new FrecencyStore(Path.Combine(tempDir, "frecency.db"));
            await frecency.InitializeAsync();

            UnifiedSearchItem often = File(@"D:\w\often.txt", 100);
            UnifiedSearchItem recent = File(@"D:\w\recent.txt", 200);
            UnifiedSearchItem never = File(@"D:\w\never.txt", 900);

            long old = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
            long fresh = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
            for (int i = 0; i < 5; i++)
            {
                await frecency.RecordLaunchAsync(often.ItemKey, often.Title, often.Subtitle, false, utcTicksOverride: old);
            }

            await frecency.RecordLaunchAsync(recent.ItemKey, recent.Title, recent.Subtitle, false, utcTicksOverride: fresh);

            var sorter = new SearchResultSorter(frecency);

            var byFrequency = new SortingSettings { GlobalRules = [SortRule.Create(SortCriterion.UsageFrequency)] };
            Assert.Equal(Keys([often, recent, never]), Keys(sorter.Sort([never, recent, often], byFrequency, "")));

            var byRecency = new SortingSettings { GlobalRules = [SortRule.Create(SortCriterion.RecentlyUsed)] };
            Assert.Equal(Keys([recent, often, never]), Keys(sorter.Sort([never, often, recent], byRecency, "")));

            // Ascending recency still keeps never-used items at the bottom.
            var oldestFirst = new SortingSettings { GlobalRules = [new SortRule(SortCriterion.RecentlyUsed, SortDirection.Ascending)] };
            Assert.Equal(Keys([often, recent, never]), Keys(sorter.Sort([never, recent, often], oldestFirst, "")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ModifiedTimeRule_UsesPrefetchedTimestamps_AndSinksUnknownItems()
    {
        var times = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase)
        {
            [@"D:\m\old.txt"] = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks,
            [@"D:\m\new.txt"] = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks,
            [@"D:\m\gone.txt"] = null
        };
        using var cache = new FileTimestampCache(p => times.TryGetValue(p, out long? t) ? t : null);

        UnifiedSearchItem oldFile = File(@"D:\m\old.txt", 900);
        UnifiedSearchItem newFile = File(@"D:\m\new.txt", 100);
        UnifiedSearchItem gone = File(@"D:\m\gone.txt", 999);

        await cache.PrefetchAsync([oldFile.ItemKey, newFile.ItemKey, gone.ItemKey], TimeSpan.FromSeconds(5));

        var sorter = new SearchResultSorter(timestamps: cache);
        var newest = new SortingSettings { GlobalRules = [SortRule.Create(SortCriterion.ModifiedTime)] };
        Assert.Equal(Keys([newFile, oldFile, gone]), Keys(sorter.Sort([gone, oldFile, newFile], newest, "")));

        var oldest = new SortingSettings { GlobalRules = [new SortRule(SortCriterion.ModifiedTime, SortDirection.Ascending)] };
        Assert.Equal(Keys([oldFile, newFile, gone]), Keys(sorter.Sort([gone, newFile, oldFile], oldest, "")));
    }

    [Fact]
    public void MatchQuality_RanksExactThenPrefixThenContainsThenFuzzy()
    {
        UnifiedSearchItem fuzzy = File(@"D:\q\wodewendang.txt", 5000);
        UnifiedSearchItem contains = File(@"D:\q\my-notes.md", 4000);
        UnifiedSearchItem prefix = File(@"D:\q\notes-2026.md", 3000);
        UnifiedSearchItem exact = File(@"D:\q\notes.txt", 10);

        var settings = new SortingSettings { GlobalRules = [SortRule.Create(SortCriterion.MatchQuality), SortRule.Create(SortCriterion.SmartScore)] };
        List<UnifiedSearchItem> sorted = new SearchResultSorter().Sort([fuzzy, contains, prefix, exact], settings, "notes");

        Assert.Equal(Keys([exact, prefix, contains, fuzzy]), Keys(sorted));
        Assert.Equal(3, SearchResultSorter.ComputeMatchTier("Notes.txt", "notes"));
        Assert.Equal(1, SearchResultSorter.ComputeMatchTier("my notes 2026", "2026 notes"));
        Assert.Equal(0, SearchResultSorter.ComputeMatchTier("anything", "*.pdf"));
    }

    [Fact]
    public void NameRule_UsesNaturalNumericOrdering_AndPathDepthPrefersShallowItems()
    {
        UnifiedSearchItem f10 = File(@"D:\n\file10.txt", 1);
        UnifiedSearchItem f2 = File(@"D:\n\file2.txt", 1);
        UnifiedSearchItem f1 = File(@"D:\n\File1.txt", 1);

        var byName = new SortingSettings { GlobalRules = [SortRule.Create(SortCriterion.Name)] };
        Assert.Equal(Keys([f1, f2, f10]), Keys(new SearchResultSorter().Sort([f10, f2, f1], byName, "")));

        UnifiedSearchItem deep = Folder(@"D:\a\b\c\target", 900);
        UnifiedSearchItem shallow = Folder(@"D:\target", 100);
        var byDepth = new SortingSettings { GlobalRules = [SortRule.Create(SortCriterion.PathDepth)] };
        Assert.Equal(Keys([shallow, deep]), Keys(new SearchResultSorter().Sort([deep, shallow], byDepth, "")));
    }

    [Fact]
    public void Classifier_MapsSourcesAndExtensions()
    {
        Assert.Equal(ResultCategory.Application, ResultCategoryClassifier.Classify(App("Code", 1)));
        Assert.Equal(ResultCategory.Folder, ResultCategoryClassifier.Classify(Folder(@"D:\src", 1)));
        Assert.Equal(ResultCategory.Document, ResultCategoryClassifier.Classify(File(@"D:\a.DOCX", 1)));
        Assert.Equal(ResultCategory.Image, ResultCategoryClassifier.Classify(File(@"D:\a.jpeg", 1)));
        Assert.Equal(ResultCategory.Code, ResultCategoryClassifier.Classify(File(@"D:\a.ts", 1)));
        Assert.Equal(ResultCategory.Executable, ResultCategoryClassifier.Classify(File(@"D:\setup.exe", 1)));
        Assert.Equal(ResultCategory.File, ResultCategoryClassifier.Classify(File(@"D:\LICENSE", 1)));
        Assert.Null(ResultCategoryClassifier.Classify("calc", false, "42", "calc:42"));
        Assert.Null(ResultCategoryClassifier.Classify("system", false, ">quit", "sys:quit"));
    }

    [Fact]
    public void Normalize_DropsDuplicatesAndFixesIrreversibleDirections()
    {
        var raw = new SortingSettings
        {
            CategoryPriority = [ResultCategory.Folder, ResultCategory.Folder, (ResultCategory)999, ResultCategory.Application],
            GlobalRules =
            [
                new SortRule(SortCriterion.SmartScore, SortDirection.Ascending),
                SortRule.Create(SortCriterion.Name),
                new SortRule(SortCriterion.Name, SortDirection.Descending),
                new SortRule((SortCriterion)42, SortDirection.Ascending)
            ]
        };

        SortingSettings normalized = raw.Normalize();

        Assert.Equal(new[] { ResultCategory.Folder, ResultCategory.Application }, normalized.CategoryPriority);
        Assert.Equal(
            new[] { new SortRule(SortCriterion.SmartScore, SortDirection.Descending), new SortRule(SortCriterion.Name, SortDirection.Ascending) },
            normalized.GlobalRules);
    }

    [Fact]
    public void SortingSettings_RoundTripThroughSettingsJson_AndLegacyFilesGetDefaults()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_SortCfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string path = Path.Combine(tempDir, "settings.json");
        try
        {
            var store = new AppSettingsStore(path);
            AppSettings defaults = store.Load();
            Assert.Equal(SortingSettings.DefaultCategoryPriority, defaults.Sorting.CategoryPriority);
            Assert.Equal(SortingSettings.DefaultGlobalRules, defaults.Sorting.GlobalRules);

            store.Save(defaults with
            {
                Sorting = new SortingSettings
                {
                    CategoryPriority = [ResultCategory.Application, ResultCategory.Document],
                    GlobalRules = [new SortRule(SortCriterion.ModifiedTime, SortDirection.Ascending), SortRule.Create(SortCriterion.SmartScore)]
                }
            });

            AppSettings reloaded = store.Load();
            Assert.Equal(new[] { ResultCategory.Application, ResultCategory.Document }, reloaded.Sorting.CategoryPriority);
            Assert.Equal(
                new[] { new SortRule(SortCriterion.ModifiedTime, SortDirection.Ascending), new SortRule(SortCriterion.SmartScore, SortDirection.Descending) },
                reloaded.Sorting.GlobalRules);

            // Settings written by older builds have no "sorting" node at all.
            System.IO.File.WriteAllText(path, """{ "themeId": "win11-mica", "favoriteFolders": [] }""");
            AppSettings legacy = store.Load();
            Assert.Equal(SortingSettings.DefaultCategoryPriority, legacy.Sorting.CategoryPriority);
            Assert.Equal(SortingSettings.DefaultGlobalRules, legacy.Sorting.GlobalRules);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class StubAppsPlugin : ISnapFindPlugin
    {
        public PluginMetadata Metadata { get; } = new("test.apps", "Apps", new Version(1, 0, 0), []);
        public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<SearchResultItem>>(
                [new SearchResultItem(@"C:\Start\Report Studio.lnk", "Report Studio", "应用", 520, "app")]);
        public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ContextAction>>([]);
        public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Orchestrator_AppliesLiveSortingSettingsToEveryBatch()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_SortOrch_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await using var frecency = new FrecencyStore(Path.Combine(tempDir, "frecency.db"));
            await frecency.InitializeAsync();
            // Launch the document twice so it clearly leads with type grouping disabled.
            await frecency.RecordLaunchAsync(@"D:\Work\report.docx", "report.docx", @"D:\Work", false);
            await frecency.RecordLaunchAsync(@"D:\Work\report.docx", "report.docx", @"D:\Work", false);
            await frecency.RecordLaunchAsync(@"D:\Work\Reports", "Reports", @"D:\Work", true, kind: "folder");

            SortingSettings current = new() { CategoryPriority = [] };
            var orchestrator = new SearchOrchestrator(frecency, null, [new StubAppsPlugin()], sortingProvider: () => current);

            List<SearchBatchResult> batches = [];
            await orchestrator.SearchProgressiveAsync("report", batches.Add, CancellationToken.None);
            Assert.Equal(@"D:\Work\report.docx", batches[^1].Items[0].ItemKey);

            current = new SortingSettings();
            batches.Clear();
            await orchestrator.SearchProgressiveAsync("report", batches.Add, CancellationToken.None);

            string[] expected = [@"C:\Start\Report Studio.lnk", @"D:\Work\Reports", @"D:\Work\report.docx"];
            Assert.Equal(expected, Keys(batches[^1].Items));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
