using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Settings;
using SnapFind.Core.Themes;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class JsoncSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"SnapFind_Jsonc_{Guid.NewGuid():N}");

    public JsoncSettingsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Crlf(string text) => text.ReplaceLineEndings("\r\n");

    [Fact]
    public void ResultLimit_RoundTripsAndClampsWithoutChangingRecentCount()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        using var store = new AppSettingsStore(path);
        Assert.Equal(50, store.Load().LauncherResultLimit);
        store.Save(new AppSettings { LauncherResultLimit = 5, LauncherRecentCount = 23 });
        Assert.Equal(5, store.Load().LauncherResultLimit);
        Assert.Equal(23, store.Load().LauncherRecentCount);
        Assert.Contains("resultLimit", File.ReadAllText(store.SchemaFilePath), StringComparison.Ordinal);
        foreach ((string input, int expected) in new[] { ("-1", 1), ("0", 1), ("999", 50), ("null", 50), ("1.3", 50), ("\"错误\"", 50) })
        {
            File.WriteAllText(path, "{\"search\":{\"resultLimit\":" + input + "}}");
            Assert.Equal(expected, store.Load().LauncherResultLimit);
        }
    }

    [Fact]
    public void SearchAndQuickSwitchToggles_DefaultOnAndRoundTripIndependently()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        File.WriteAllText(path, """
            {
              "search": { "disabledCommonTools": ["cmd", "plugin:example:tool"] },
              "quickSwitch": { "enabled": false }
            }
            """);
        using var store = new AppSettingsStore(path);
        AppSettings original = store.Load();
        JsonNode sections = JsonNode.Parse(File.ReadAllText(store.SchemaFilePath))!["properties"]!;

        (string Section, string Key, Func<AppSettings, bool> Enabled, Func<AppSettings, AppSettings> Disable)[] toggles =
        [
            ("search", "enableFolderFilter", s => s.EnableFolderFilter, s => s with { EnableFolderFilter = false }),
            ("search", "enableFileFilter", s => s.EnableFileFilter, s => s with { EnableFileFilter = false }),
            ("search", "enableCalculator", s => s.EnableCalculator, s => s with { EnableCalculator = false }),
            ("search", "enableCommands", s => s.EnableCommands, s => s with { EnableCommands = false }),
            ("search", "enableCommonTools", s => s.EnableCommonTools, s => s with { EnableCommonTools = false }),
            ("search", "showResultType", s => s.ShowResultType, s => s with { ShowResultType = false }),
            ("quickSwitch", "showType", s => s.ShowQuickSwitchType, s => s with { ShowQuickSwitchType = false })
        ];
        foreach (var toggle in toggles)
        {
            Assert.True(toggle.Enabled(original));
            JsonNode schema = sections[toggle.Section]!["properties"]![toggle.Key]!;
            Assert.Equal("boolean", schema["type"]!.GetValue<string>());
            Assert.True(schema["default"]!.GetValue<bool>());

            store.Save(toggle.Disable(original));
            Assert.False(ParseJsonc(File.ReadAllText(path))![toggle.Section]![toggle.Key]!.GetValue<bool>());
            AppSettings loaded = store.Load();
            foreach (var other in toggles)
                Assert.Equal(other.Key != toggle.Key, other.Enabled(loaded));
            Assert.False(loaded.EnableQuickSwitch);
            Assert.Equal(original.DisabledCommonTools, loaded.DisabledCommonTools);
        }
    }

    [Fact]
    public void CommonTools_DefaultsOnForExistingSettings_AndRoundTrips()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        File.WriteAllText(path, """{"search":{"recentCount":3}}""");
        using var store = new AppSettingsStore(path);
        AppSettings current = store.Load();
        Assert.Empty(current.DisabledCommonTools);
        store.Save(current with { DisabledCommonTools = ["cmd", "plugin:removed:test"] });
        Assert.Equal(["cmd", "plugin:removed:test"], store.Load().DisabledCommonTools);
        Assert.Equal(3, store.Load().LauncherRecentCount);
        Assert.Contains("disabledCommonTools", File.ReadAllText(store.SchemaFilePath), StringComparison.Ordinal);
        File.WriteAllText(path, """{"search":{"commonTools":false}}""");
        AppSettings legacy = store.Load();
        Assert.Equal(11, legacy.DisabledCommonTools.Count);
        store.Save(legacy with { DisabledCommonTools = legacy.DisabledCommonTools.Where(id => id != "cmd").ToArray() });
        Assert.DoesNotContain("cmd", store.Load().DisabledCommonTools);
        Assert.Contains("cmda", store.Load().DisabledCommonTools);
    }

    private static JsonNode? ParseJsonc(string text)
        => JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

    // ------------------------------------------------------------------ JsoncPatcher

    [Fact]
    public void Patcher_ReplacesOnlyTheTargetValue_KeepingCommentsCrlfAndMultibyteText()
    {
        string input = Crlf("""
            // 用户注释：保持原样 ✓
            {
              /* 块注释 */ "general": {
                "hotKey": "Alt+Space", // 行尾注释
                "label": "中文 \"引号\" 文本"
              },
              "after": true
            }
            """);

        string output = JsoncPatcher.SetValue(input, ["general", "hotKey"], JsonValue.Create("Ctrl+Space"));

        Assert.Equal(input.Replace("\"Alt+Space\"", "\"Ctrl+Space\"", StringComparison.Ordinal), output);

        string output2 = JsoncPatcher.SetValue(input, ["general", "label"], JsonValue.Create("新值"));
        Assert.Equal(input.Replace("\"中文 \\\"引号\\\" 文本\"", "\"新值\"", StringComparison.Ordinal), output2);
    }

    [Fact]
    public void Patcher_InsertsIntoExistingParent_AddingCommaAfterLastMemberEvenWithTrailingComment()
    {
        string input = Crlf("""
            {
              "general": {
                "hotKey": "Alt+Space" // 注释里的逗号, 不算
              }
            }
            """);

        string output = JsoncPatcher.SetValue(input, ["general", "launchAtStartup"], JsonValue.Create(true));

        Assert.Equal(Crlf("""
            {
              "general": {
                "hotKey": "Alt+Space", // 注释里的逗号, 不算
                "launchAtStartup": true
              }
            }
            """), output);
    }

    [Fact]
    public void Patcher_RespectsExistingTrailingComma()
    {
        string input = "{\n  \"a\": 1,\n}\n";
        string output = JsoncPatcher.SetValue(input, ["b"], JsonValue.Create(2));
        Assert.Equal("{\n  \"a\": 1,\n  \"b\": 2,\n}\n", output);
    }

    [Fact]
    public void Patcher_CreatesMissingParentObjectsWithMultiLineLayout()
    {
        string input = "{\n  \"general\": {}\n}\n";
        string output = JsoncPatcher.SetValue(input, ["plugins", "disabled"], new JsonArray("a", "b"));

        Assert.Equal("{\n  \"general\": {},\n  \"plugins\": {\n    \"disabled\": [\n      \"a\",\n      \"b\"\n    ]\n  }\n}\n", output);
        Assert.Equal(["a", "b"], ParseJsonc(output)!["plugins"]!["disabled"]!.AsArray().Select(n => n!.GetValue<string>()));
    }

    [Fact]
    public void Patcher_HandlesInlineObjects()
    {
        Assert.Equal("{ \"a\": 1, \"b\": \"x\" }", JsoncPatcher.SetValue("{ \"a\": 1 }", ["b"], JsonValue.Create("x")));
        Assert.Equal("{ \"b\": { \"c\": true } }", JsoncPatcher.SetValue("{}", ["b", "c"], JsonValue.Create(true)));
        Assert.Equal("{ \"a\": 1, \"b\": 2 }", JsoncPatcher.SetValue("{ \"a\": 1, }", ["b"], JsonValue.Create(2)));
    }

    [Fact]
    public void Patcher_ReplacesMultiLineArraysAndNonObjectIntermediates()
    {
        string input = "{\n  \"list\": [\n    \"x\",\n    \"y\"\n  ],\n  \"plugins\": 5\n}";

        string shrunk = JsoncPatcher.SetValue(input, ["list"], new JsonArray());
        Assert.Equal("{\n  \"list\": [],\n  \"plugins\": 5\n}", shrunk);

        string replaced = JsoncPatcher.SetValue(input, ["plugins", "disabled"], new JsonArray("z"));
        Assert.Equal(["z"], ParseJsonc(replaced)!["plugins"]!["disabled"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Contains("\"x\"", replaced, StringComparison.Ordinal);
    }

    [Fact]
    public void Patcher_IgnoresSameNamedKeysOutsideThePath()
    {
        string input = "{\n  \"other\": { \"hotKey\": \"keep\" },\n  \"general\": { \"hotKey\": \"old\" }\n}";
        string output = JsoncPatcher.SetValue(input, ["general", "hotKey"], JsonValue.Create("new"));
        Assert.Equal("{\n  \"other\": { \"hotKey\": \"keep\" },\n  \"general\": { \"hotKey\": \"new\" }\n}", output);
    }

    // ------------------------------------------------------------------ AppSettingsStore

    [Fact]
    public void Store_FirstLoadWritesCommentedTemplateAndSchema()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        using var store = new AppSettingsStore(path);

        AppSettings settings = store.Load();
        Assert.Null(store.LastLoadError);
        Assert.Equal(new AppSettings().HotKeyPreset, settings.HotKeyPreset);

        string text = File.ReadAllText(path);
        Assert.StartsWith("// SnapFind", text, StringComparison.Ordinal);
        Assert.Contains("\"$schema\": \"./settings.schema.json\"", text, StringComparison.Ordinal);
        Assert.Contains("\r\n", text, StringComparison.Ordinal);
        Assert.False(File.ReadAllBytes(path).AsSpan().StartsWith(Encoding.UTF8.Preamble), "settings.jsonc must be UTF-8 without BOM");
        Assert.True(AppSettingsStore.TryParse(text, out _, out _));

        JsonNode schema = JsonNode.Parse(File.ReadAllText(store.SchemaFilePath))!;
        // Built-in IDs are suggestions only (no enum): custom themes from themes/<id>/theme.json must validate too.
        JsonNode themeSchema = schema["properties"]!["appearance"]!["properties"]!["theme"]!;
        Assert.Null(themeSchema["enum"]);
        Assert.Equal(BuiltInThemes.All.Count, themeSchema["examples"]!.AsArray().Count);
        Assert.NotNull(schema["properties"]!["plugins"]!["properties"]!["triggerOverrides"]);
    }

    [Fact]
    public void Store_SavePatchesOnlyChangedFields_AndKeepsUserComments()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        File.WriteAllText(path, Crlf("""
            // 我自己的说明，不要删
            {
              "general": {
                "hotKey": "Alt+Space", // 我喜欢这个
                "doubleCtrlHotKey": true,
              },
              /* 外观 */
              "appearance": { "theme": "liquid-glass" },
            }
            """));

        using var store = new AppSettingsStore(path);
        AppSettings loaded = store.Load();
        Assert.Equal("liquid-glass", loaded.ThemeId);

        store.Save(loaded with
        {
            HotKeyPreset = "Ctrl+Space",
            FavoriteFolders = [@"D:\工作", @"C:\Projects"],
            PluginTriggerOverrides = new Dictionary<string, string> { ["gh-search"] = "g" }
        });

        string text = File.ReadAllText(path);
        Assert.Contains("// 我自己的说明，不要删", text, StringComparison.Ordinal);
        Assert.Contains("\"hotKey\": \"Ctrl+Space\", // 我喜欢这个", text, StringComparison.Ordinal);
        Assert.Contains("/* 外观 */", text, StringComparison.Ordinal);
        Assert.Contains("\"appearance\": { \"theme\": \"liquid-glass\" }", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\"launchAtStartup\"", text, StringComparison.Ordinal); // unchanged defaults are not injected
        Assert.DoesNotContain("\n\n\n", text.Replace("\r", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);

        AppSettings reloaded = store.Load();
        Assert.Equal("Ctrl+Space", reloaded.HotKeyPreset);
        Assert.Equal([@"D:\工作", @"C:\Projects"], reloaded.FavoriteFolders);
        Assert.Equal("g", reloaded.PluginTriggerOverrides["gh-search"]);
        Assert.Equal("liquid-glass", reloaded.ThemeId);

        DateTime stamp = File.GetLastWriteTimeUtc(path);
        string before = File.ReadAllText(path);
        store.Save(reloaded);
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void Store_FieldsWithWrongTypesFallBackIndividually()
    {
        Assert.True(AppSettingsStore.TryParse("""
            { "general": { "hotKey": 42, "doubleCtrlHotKey": false }, "appearance": { "colorMode": "dark" } }
            """, out AppSettings s, out string? error));
        Assert.Null(error);
        Assert.Equal(new AppSettings().HotKeyPreset, s.HotKeyPreset);
        Assert.False(s.EnableDoubleCtrlHotKey);
        Assert.Equal(ThemeColorMode.Dark, s.ColorMode);
    }

    [Fact]
    public void Store_LauncherRecentCount_DefaultsToZero_RoundTrips_AndIsClamped()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        using var store = new AppSettingsStore(path);

        AppSettings defaults = store.Load();
        Assert.Equal(0, defaults.LauncherRecentCount);
        Assert.Contains("\"recentCount\": 0", File.ReadAllText(path), StringComparison.Ordinal);

        JsonNode recentSchema = JsonNode.Parse(File.ReadAllText(store.SchemaFilePath))!["properties"]!["search"]!["properties"]!["recentCount"]!;
        Assert.Equal("integer", recentSchema["type"]!.GetValue<string>());
        Assert.Equal(AppSettings.MaxLauncherRecentCount, recentSchema["maximum"]!.GetValue<int>());
        Assert.Equal(0, recentSchema["default"]!.GetValue<int>());

        store.Save(defaults with { LauncherRecentCount = 8 });
        Assert.Contains("\"recentCount\": 8", File.ReadAllText(path), StringComparison.Ordinal);
        Assert.Equal(8, store.Load().LauncherRecentCount);

        File.WriteAllText(path, """{ "search": { "recentCount": 999 } }""");
        Assert.Equal(AppSettings.MaxLauncherRecentCount, store.Load().LauncherRecentCount);

        File.WriteAllText(path, """{ "search": { "recentCount": -3 } }""");
        Assert.Equal(0, store.Load().LauncherRecentCount);

        File.WriteAllText(path, """{ "search": { "recentCount": 7.6 } }""");
        Assert.Equal(8, store.Load().LauncherRecentCount);

        File.WriteAllText(path, """{ "search": { "recentCount": "10" }, "general": { "doubleCtrlHotKey": false } }""");
        AppSettings wrongType = store.Load();
        Assert.Equal(0, wrongType.LauncherRecentCount);
        Assert.False(wrongType.EnableDoubleCtrlHotKey);
    }

    [Fact]
    public void Store_SortingRoundTripsAsReadableStrings_AndInsertsMissingSection()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        File.WriteAllText(path, Crlf("""
            {
              "general": { "hotKey": "Alt+Space" },
            }
            """));

        using var store = new AppSettingsStore(path);
        AppSettings loaded = store.Load();
        Assert.Equal([ResultCategory.Application, ResultCategory.Folder], loaded.Sorting.CategoryPriority);
        Assert.Equal(SortingSettings.DefaultGlobalRules, loaded.Sorting.GlobalRules);

        store.Save(loaded with
        {
            Sorting = new SortingSettings
            {
                CategoryPriority = [ResultCategory.Folder, ResultCategory.Application],
                GlobalRules = [new SortRule(SortCriterion.UsageFrequency, SortDirection.Descending), new SortRule(SortCriterion.Name, SortDirection.Ascending)]
            }
        });

        JsonNode sorting = ParseJsonc(File.ReadAllText(path))!["sorting"]!;
        Assert.Equal(["Folder", "Application"], sorting["categoryPriority"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["UsageFrequency:desc", "Name:asc"], sorting["globalRules"]!.AsArray().Select(n => n!.GetValue<string>()));

        AppSettings reloaded = store.Load();
        Assert.Equal([ResultCategory.Folder, ResultCategory.Application], reloaded.Sorting.CategoryPriority);
        Assert.Equal(
            [new SortRule(SortCriterion.UsageFrequency, SortDirection.Descending), new SortRule(SortCriterion.Name, SortDirection.Ascending)],
            reloaded.Sorting.GlobalRules);
    }

    [Fact]
    public void Store_PriorityRulesPreserveVariablesAndAllowEmptyOverrides()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        File.WriteAllText(path, """{"sorting": {"categoryPriority": []}}""");
        using var store = new AppSettingsStore(path);
        AppSettings settings = store.Load();
        Assert.Empty(settings.Sorting.CategoryPriority);
        Assert.NotEmpty(settings.Sorting.PriorityRules);
        Assert.True(settings.Sorting.DeprioritizeHiddenAndSystem);
        JsonNode schema = JsonNode.Parse(File.ReadAllText(store.SchemaFilePath))!["properties"]!["sorting"]!["properties"]!;
        Assert.True(schema["deprioritizeHiddenAndSystem"]!["default"]!.GetValue<bool>());
        Assert.Equal("object", schema["priorityRules"]!["items"]!["type"]!.GetValue<string>());

        PriorityRule[] rules =
        [
            new(FilePriority.High, @"%USERPROFILE%\工作"),
            new(FilePriority.Normal, @"%USERPROFILE%\工作\归档"),
            new(FilePriority.Low, @"\.tmp$", IsRegex: true)
        ];
        store.Save(settings with { Sorting = settings.Sorting with { PriorityRules = rules, DeprioritizeHiddenAndSystem = false } });
        var reloaded = store.Load();
        Assert.Equal(rules, reloaded.Sorting.PriorityRules);
        Assert.False(reloaded.Sorting.DeprioritizeHiddenAndSystem);
        Assert.Empty(reloaded.Sorting.CategoryPriority);
        store.Save(settings with { Sorting = settings.Sorting with { PriorityRules = [] } });
        Assert.Empty(store.Load().Sorting.PriorityRules);
    }

    [Fact]
    public void Store_PriorityRulesIgnoreInvalidEntriesIndividually()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        File.WriteAllText(path, """
            { "sorting": { "priorityRules": [
              { "priority": "High", "pattern": 17 },
              { "priority": "normal", "pattern": "C:\\Work" },
              { "priority": "NoIndex", "pattern": "C:\\Documents" },
              { "priority": "Low", "pattern": "[", "isRegex": true },
              { "priority": "High", "pattern": "C:\\Tmp", "isRegex": "yes" }
            ] } }
            """);
        using var store = new AppSettingsStore(path);
        Assert.Equal(new PriorityRule(FilePriority.Normal, @"C:\Work"), Assert.Single(store.Load().Sorting.PriorityRules));
    }

    [Fact]
    public void Store_SortingParsingIsLenient()
    {
        Assert.True(AppSettingsStore.TryParse("""
            {
              "sorting": {
                "categoryPriority": ["image", "Nope", 3, "Folder"],
                "globalRules": ["modifiedtime:ASC", "SmartScore:asc", "Bogus", "Name:sideways", "PathDepth"]
              }
            }
            """, out AppSettings s, out string? error));
        Assert.Null(error);
        Assert.Equal([ResultCategory.Image, ResultCategory.Folder], s.Sorting.CategoryPriority);
        Assert.Equal(
            [
                new SortRule(SortCriterion.ModifiedTime, SortDirection.Ascending),
                new SortRule(SortCriterion.SmartScore, SortDirection.Descending), // fixed direction ignores ":asc"
                new SortRule(SortCriterion.Name, SortDirection.Ascending), // unknown suffix keeps the default
                new SortRule(SortCriterion.PathDepth, SortDirection.Ascending)
            ],
            s.Sorting.GlobalRules);
    }

    [Fact]
    public void Store_MigratesLegacySettingsJsonOnce()
    {
        string legacy = Path.Combine(_dir, "settings.json");
        File.WriteAllText(legacy, """
            { "themeId": "liquid-glass", "colorMode": "Light", "hotKeyPreset": "Ctrl+Space", "enableDoubleCtrlHotKey": false, "favoriteFolders": ["D:\\Work"] }
            """);
        string path = Path.Combine(_dir, "settings.jsonc");

        using var store = new AppSettingsStore(path, legacy);
        AppSettings migrated = store.Load();

        Assert.Equal("liquid-glass", migrated.ThemeId);
        Assert.Equal(ThemeColorMode.Light, migrated.ColorMode);
        Assert.Equal("Ctrl+Space", migrated.HotKeyPreset);
        Assert.False(migrated.EnableDoubleCtrlHotKey);
        Assert.Equal([@"D:\Work"], migrated.FavoriteFolders);
        Assert.False(File.Exists(legacy));
        Assert.True(File.Exists(legacy + ".bak"));
        Assert.Contains("\"hotKey\": \"Ctrl+Space\"", File.ReadAllText(path), StringComparison.Ordinal);

        // A legacy file reappearing later must not override the jsonc.
        File.WriteAllText(legacy, """{ "hotKeyPreset": "Alt+F" }""");
        Assert.Equal("Ctrl+Space", new AppSettingsStore(path, legacy).Load().HotKeyPreset);
    }

    [Fact]
    public void Store_CorruptFileIsKeptOnLoad_AndBackedUpBeforeSaveRewritesIt()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        File.WriteAllText(path, "{ \"general\": { \"hotKey\": ");

        using var store = new AppSettingsStore(path);
        AppSettings fallback = store.Load();
        Assert.NotNull(store.LastLoadError);
        Assert.Equal(new AppSettings().HotKeyPreset, fallback.HotKeyPreset);
        Assert.Equal("{ \"general\": { \"hotKey\": ", File.ReadAllText(path)); // user's half-typed edit is not clobbered by Load

        store.Save(fallback with { ThemeId = "liquid-glass" });
        string backup = Assert.Single(Directory.GetFiles(_dir, "settings.jsonc.corrupt-*.bak"));
        Assert.Equal("{ \"general\": { \"hotKey\": ", File.ReadAllText(backup));
        Assert.Equal("liquid-glass", store.Load().ThemeId);
        Assert.Null(store.LastLoadError);
    }

    [Fact]
    public async Task Store_HotReloadsExternalEdits_IgnoresOwnWrites_AndReportsSyntaxErrors()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        using var store = new AppSettingsStore(path);
        AppSettings initial = store.Load();

        var changed = new List<AppSettings>();
        var failed = new List<string>();
        var changedSignal = new SemaphoreSlim(0);
        var failedSignal = new SemaphoreSlim(0);
        store.ExternallyChanged += s => { lock (changed) changed.Add(s); changedSignal.Release(); };
        store.ExternalChangeFailed += e => { lock (failed) failed.Add(e); failedSignal.Release(); };
        store.StartWatching();

        // Our own save must not echo back as an external change.
        store.Save(initial with { ThemeId = "liquid-glass" });
        Assert.False(await changedSignal.WaitAsync(TimeSpan.FromMilliseconds(800)));

        // External editor (non-atomic write, like Notepad).
        string text = File.ReadAllText(path);
        File.WriteAllText(path, text.Replace("\"hotKey\": \"Alt+Space\"", "\"hotKey\": \"Ctrl+Shift+Space\"", StringComparison.Ordinal));
        Assert.True(await changedSignal.WaitAsync(TimeSpan.FromSeconds(5)), "external edit was not picked up");
        AppSettings latest;
        lock (changed) latest = changed[^1];
        Assert.Equal("Ctrl+Shift+Space", latest.HotKeyPreset);
        Assert.Equal("liquid-glass", latest.ThemeId);

        File.WriteAllText(path, "{ oops");
        Assert.True(await failedSignal.WaitAsync(TimeSpan.FromSeconds(5)), "syntax error was not reported");
        lock (failed) Assert.Contains("语法错误", failed[^1], StringComparison.Ordinal);
    }
}
