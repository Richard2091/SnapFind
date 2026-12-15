using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFind.App.Services;
using SnapFind.Core.Settings;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class ThemeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"SnapFind_Themes_{Guid.NewGuid():N}");

    public ThemeTests() => Directory.CreateDirectory(_dir);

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

    /// <summary>The theme.json example from docs/ui-and-extensibility.md §2.1 (plus a JSONC comment).</summary>
    private const string SpecExampleJson = """
        {
          "$schema": "../theme.schema.json",
          "id": "my-glass",
          "name": "My Custom Glass",
          "base": "liquid-glass",
          "backdrop": "Acrylic",
          // 只定制深色外观，浅色沿用 liquid-glass
          "dark": {
            "surfaceBg": "#66181A20",
            "surfaceBorder": "#55FFFFFF",
            "specularHighlight": "#77FFFFFF",
            "accent": "#60CDFF",
            "itemHoverBg": "#22FFFFFF",
            "itemSelectedBg": "#38FFFFFF",
            "textPrimary": "#F8FAFC",
            "textSecondary": "#94A3B8"
          },
          "metrics": {
            "cornerStyle": "round",
            "fallbackCornerRadius": 12,
            "itemCornerRadius": 10,
            "itemHeight": 46,
            "fontFamily": "Segoe UI Variable, Microsoft YaHei UI",
            "specularOpacity": 0.65
          }
        }
        """;

    private static string ValidPalette(string accent = "#60CDFF") => $$"""
        {
          "surfaceBg": "#F0101214",
          "surfaceBorder": "#33FFFFFF",
          "specularHighlight": "#66FFFFFF",
          "accent": "{{accent}}",
          "itemHoverBg": "#14FFFFFF",
          "itemSelectedBg": "#28FFFFFF",
          "textPrimary": "#FAFAFA",
          "textSecondary": "#A1A1AA"
        }
        """;

    private static string ValidThemeJson(string accent = "#60CDFF") => $$"""
        { "name": "测试主题", "dark": {{ValidPalette(accent)}} }
        """;

    private string WriteTheme(string id, string json)
    {
        string dir = Path.Combine(_dir, id);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, ThemeFileParser.FileName);
        File.WriteAllText(path, json);
        return path;
    }

    private static Color BrushColor(ResourceDictionary dict, string key) => ((SolidColorBrush)dict[key]).Color;

    [Fact]
    public void BuiltInThemes_EachThemeDefinesDistinctValidLightAndDarkPalettes()
    {
        Assert.NotEmpty(BuiltInThemes.All);

        foreach (ThemeDefinition theme in BuiltInThemes.All)
        {
            Assert.NotNull(theme.Light);
            Assert.NotNull(theme.Dark);
            Assert.NotEqual(theme.Light.WindowBg, theme.Dark.WindowBg);
            Assert.NotEqual(theme.Light.TextPrimary, theme.Dark.TextPrimary);

            // Verify every color token in both palettes parses cleanly as a WPF Color
            AssertValidHex(theme.Light.WindowBg);
            AssertValidHex(theme.Light.SidebarBg);
            AssertValidHex(theme.Light.MiniBg);
            AssertValidHex(theme.Light.MenuBg);
            AssertValidHex(theme.Light.BorderTopLeft);
            AssertValidHex(theme.Light.BorderMid);
            AssertValidHex(theme.Light.BorderBottomRight);
            AssertValidHex(theme.Light.TextPrimary);
            AssertValidHex(theme.Light.TextSecondary);
            AssertValidHex(theme.Light.TextMuted);
            AssertValidHex(theme.Light.Accent);
            AssertValidHex(theme.Light.HoverBg);
            AssertValidHex(theme.Light.SelectedBg);
            AssertValidHex(theme.Light.FooterBg);
            AssertValidHex(theme.Light.Divider);
            AssertValidHex(theme.Light.WarningText);
            AssertValidHex(theme.Light.ToastText);

            AssertValidHex(theme.Dark.WindowBg);
            AssertValidHex(theme.Dark.SidebarBg);
            AssertValidHex(theme.Dark.MiniBg);
            AssertValidHex(theme.Dark.MenuBg);
            AssertValidHex(theme.Dark.BorderTopLeft);
            AssertValidHex(theme.Dark.BorderMid);
            AssertValidHex(theme.Dark.BorderBottomRight);
            AssertValidHex(theme.Dark.TextPrimary);
            AssertValidHex(theme.Dark.TextSecondary);
            AssertValidHex(theme.Dark.TextMuted);
            AssertValidHex(theme.Dark.Accent);
            AssertValidHex(theme.Dark.HoverBg);
            AssertValidHex(theme.Dark.SelectedBg);
            AssertValidHex(theme.Dark.FooterBg);
            AssertValidHex(theme.Dark.Divider);
            AssertValidHex(theme.Dark.WarningText);
            AssertValidHex(theme.Dark.ToastText);
        }
    }

    [Fact]
    public void ThemeDefinition_Resolve_FollowsSystemByDefaultAndAllowsExplicitLightOrDark()
    {
        ThemeDefinition theme = BuiltInThemes.GetById(BuiltInThemes.DefaultThemeId);

        (ThemePaletteSpec sysLight, bool sysLightIsDark) = theme.Resolve(ThemeColorMode.System, systemIsDark: false);
        Assert.False(sysLightIsDark);
        Assert.Equal(theme.Light, sysLight);

        (ThemePaletteSpec sysDark, bool sysDarkIsDark) = theme.Resolve(ThemeColorMode.System, systemIsDark: true);
        Assert.True(sysDarkIsDark);
        Assert.Equal(theme.Dark, sysDark);

        // Explicit Light overrides dark system
        (ThemePaletteSpec forcedLight, bool forcedLightIsDark) = theme.Resolve(ThemeColorMode.Light, systemIsDark: true);
        Assert.False(forcedLightIsDark);
        Assert.Equal(theme.Light, forcedLight);

        // Explicit Dark overrides light system
        (ThemePaletteSpec forcedDark, bool forcedDarkIsDark) = theme.Resolve(ThemeColorMode.Dark, systemIsDark: false);
        Assert.True(forcedDarkIsDark);
        Assert.Equal(theme.Dark, forcedDark);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(1, true, false)]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    public void SystemThemeDetector_ParseAppsUseLightTheme_MapsZeroToDark(object? regVal, bool fallback, bool expectedDark)
    {
        Assert.Equal(expectedDark, SystemThemeDetector.ParseAppsUseLightTheme(regVal, fallback));
    }

    // ------------------------------------------------------------------ theme.json parsing & validation

    [Fact]
    public void Parse_SpecExample_MapsTokensDerivesAccentTintsAndInheritsBaseLightPalette()
    {
        ThemeParseResult result = ThemeFileParser.Parse(SpecExampleJson, "my-glass", @"C:\t\my-glass\theme.json");

        Assert.True(result.Success, result.ErrorSummary);
        ThemeDefinition theme = result.Theme!;
        ThemeDefinition liquid = BuiltInThemes.GetById("liquid-glass");

        Assert.Equal("my-glass", theme.Id);
        Assert.Equal("My Custom Glass", theme.DisplayName);
        Assert.True(theme.IsUserDefined);
        Assert.Equal(@"C:\t\my-glass\theme.json", theme.SourcePath);

        ThemePaletteSpec dark = theme.Dark;
        Assert.Equal("#66181A20", dark.WindowBg);
        Assert.Equal("#66181A20", dark.SidebarBg);
        Assert.Equal("#66181A20", dark.MenuBg);
        Assert.Equal("#55FFFFFF", dark.BorderMid);
        Assert.Equal("#77FFFFFF", dark.BorderTopLeft);
        Assert.Equal("#77FFFFFF", dark.SpecularHighlight);
        Assert.Equal("#60CDFF", dark.Accent);
        Assert.Equal("#1E60CDFF", dark.AccentSoftBg);
        Assert.Equal("#4460CDFF", dark.SelectionBrush);
        Assert.Equal("#22FFFFFF", dark.HoverBg);
        Assert.Equal("#38FFFFFF", dark.SelectedBg);
        Assert.Equal("#F8FAFC", dark.TextPrimary);
        Assert.Equal("#F8FAFC", dark.ToastText);
        Assert.Equal("#94A3B8", dark.TextSecondary);
        Assert.Equal(liquid.Dark.TextMuted, dark.TextMuted); // not declared → inherited from base
        Assert.Equal(ThemeBackdropStyle.Acrylic, dark.Backdrop);

        Assert.Equal(liquid.Light, theme.Light); // no "light" block → base light palette unchanged

        Assert.NotNull(theme.Metrics);
        Assert.Equal(ThemeCornerStyle.Round, theme.Metrics.CornerStyle);
        Assert.Equal(46, theme.Metrics.ItemHeight);
        Assert.Equal("Segoe UI Variable, Microsoft YaHei UI", theme.Metrics.FontFamily);
        Assert.Equal(0.65, theme.Metrics.SpecularOpacity);
    }

    [Fact]
    public void Parse_OptionalTokensWinOverDerivedColors_AndBackdropAppliesToBothAppearances()
    {
        string json = $$"""
            {
              "backdrop": "mica",
              "light": {{ValidPalette("#F00")}},
              "dark": {
                "surfaceBg": "#F0101214", "surfaceBorder": "#33FFFFFF", "specularHighlight": "#66FFFFFF",
                "accent": "#80FF8800", "itemHoverBg": "#14FFFFFF", "itemSelectedBg": "#28FFFFFF",
                "textPrimary": "#FAFAFA", "textSecondary": "#A1A1AA",
                "accentSoftBg": "#11223344",
                "sidebarBg": "#FF000000",
                "textMuted": "#777777",
              },
            }
            """;

        ThemeParseResult result = ThemeFileParser.Parse(json, "orange");

        Assert.True(result.Success, result.ErrorSummary);
        ThemeDefinition theme = result.Theme!;
        Assert.Equal("orange", theme.DisplayName); // name omitted → folder ID
        Assert.Equal("#11223344", theme.Dark.AccentSoftBg);
        Assert.Equal("#48FF8800", theme.Dark.AccentBorder); // derived from accent, alpha replaced
        Assert.Equal("#FF000000", theme.Dark.SidebarBg);
        Assert.Equal("#F0101214", theme.Dark.MiniBg);
        Assert.Equal("#777777", theme.Dark.TextMuted);
        Assert.Equal("#1EFF0000", theme.Light.AccentSoftBg); // #RGB accent expanded
        Assert.Equal(ThemeBackdropStyle.Mica, theme.Light.Backdrop);
        Assert.Equal(ThemeBackdropStyle.Mica, theme.Dark.Backdrop);
    }

    [Fact]
    public void Parse_SyntaxError_ReportsLineNumberInChinese()
    {
        string json = "{\n  \"name\": \"broken\"\n  \"dark\": {}\n}";

        ThemeParseResult result = ThemeFileParser.Parse(json, "broken");

        Assert.False(result.Success);
        Assert.Null(result.Theme);
        string error = Assert.Single(result.Errors);
        Assert.Contains("语法错误", error, StringComparison.Ordinal);
        Assert.Contains("第 3 行", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_MissingRequiredTokens_NamesEveryMissingKey()
    {
        string json = """
            { "dark": { "surfaceBg": "#101214", "surfaceBorder": "#33FFFFFF", "specularHighlight": "#66FFFFFF",
                        "itemHoverBg": "#14FFFFFF", "itemSelectedBg": "#28FFFFFF", "textSecondary": "#A1A1AA" } }
            """;

        ThemeParseResult result = ThemeFileParser.Parse(json, "partial");

        Assert.False(result.Success);
        string error = Assert.Single(result.Errors);
        Assert.Contains("\"dark\" 缺少必备 Token", error, StringComparison.Ordinal);
        Assert.Contains("accent", error, StringComparison.Ordinal);
        Assert.Contains("textPrimary", error, StringComparison.Ordinal);
        Assert.DoesNotContain("surfaceBg", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "dark": {PALETTE_BAD_COLOR} }""", "dark.accent 的颜色值 \"#GGHHII\" 无效")]
    [InlineData("""{ "dark": {PALETTE_NUMBER_COLOR} }""", "dark.accent 的颜色值 123 无效")]
    [InlineData("""{ "base": "nope", "dark": {PALETTE} }""", "\"base\" 为未知的内置主题 \"nope\"")]
    [InlineData("""{ "backdrop": "Glass", "dark": {PALETTE} }""", "\"backdrop\" 为 \"Glass\"")]
    [InlineData("""{ "id": "other", "dark": {PALETTE} }""", "必须与所在文件夹名 \"custom\" 一致")]
    [InlineData("""{ "name": "no palettes" }""", "至少需要提供 \"light\" 或 \"dark\" 配色")]
    [InlineData("""{ "dark": "#000000" }""", "\"dark\" 必须是对象")]
    [InlineData("""{ "name": 42, "dark": {PALETTE} }""", "\"name\" 必须是字符串")]
    [InlineData("""{ "dark": {PALETTE}, "metrics": { "itemHeight": 500 } }""", "metrics.itemHeight 必须是 24–120 之间的数字")]
    [InlineData("""{ "dark": {PALETTE}, "metrics": { "cornerStyle": "huge" } }""", "metrics.cornerStyle")]
    [InlineData("""[ 1, 2 ]""", "根节点必须是对象")]
    public void Parse_InvalidThemes_AreRejectedWithReadableChineseErrors(string template, string expectedFragment)
    {
        string palette = ValidPalette();
        string json = template
            .Replace("{PALETTE_BAD_COLOR}", palette.Replace("\"#60CDFF\"", "\"#GGHHII\"", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("{PALETTE_NUMBER_COLOR}", palette.Replace("\"#60CDFF\"", "123", StringComparison.Ordinal), StringComparison.Ordinal)
            .Replace("{PALETTE}", palette, StringComparison.Ordinal);

        ThemeParseResult result = ThemeFileParser.Parse(json, "custom");

        Assert.False(result.Success);
        Assert.Contains(expectedFragment, result.ErrorSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_FolderNamedLikeBuiltInTheme_IsRejected()
    {
        ThemeParseResult result = ThemeFileParser.Parse(ValidThemeJson(), "Liquid-Glass");

        Assert.False(result.Success);
        Assert.Contains("与内置主题重名", result.ErrorSummary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#ABC", true)]
    [InlineData("#8ABC", true)]
    [InlineData("#AABBCC", true)]
    [InlineData("#80AABBCC", true)]
    [InlineData("AABBCC", false)]
    [InlineData("#AABBC", false)]
    [InlineData("#GGGGGG", false)]
    [InlineData("Red", false)]
    [InlineData(null, false)]
    public void IsValidColor_AcceptsOnlyWpfHexForms(string? value, bool expected)
    {
        Assert.Equal(expected, ThemeFileParser.IsValidColor(value));
        if (expected)
        {
            AssertValidHex(value!);
        }
    }

    [Theory]
    [InlineData("#abc", "#1EAABBCC")]
    [InlineData("#8abc", "#1EAABBCC")]
    [InlineData("#60CDFF", "#1E60CDFF")]
    [InlineData("#FF60CDFF", "#1E60CDFF")]
    public void WithAlpha_ReplacesAlphaForEveryHexForm(string input, string expected)
        => Assert.Equal(expected, ThemeFileParser.WithAlpha(input, 0x1E));

    [Fact]
    public void BuildSchema_RequiresCoreTokensAndAllowsOnlyKnownTokens()
    {
        JsonNode schema = JsonNode.Parse(ThemeFileParser.BuildSchema())!;
        JsonNode palette = schema["definitions"]!["palette"]!;

        string[] required = palette["required"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
        Assert.Equal(ThemeFileParser.RequiredTokenKeys, required);
        Assert.Contains("surfaceBg", required);
        Assert.Contains("textPrimary", required);
        Assert.False(palette["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(
            ThemeFileParser.RequiredTokenKeys.Count + ThemeFileParser.OptionalTokenKeys.Count,
            palette["properties"]!.AsObject().Count);
    }

    // ------------------------------------------------------------------ UserThemeCatalog (load + hot reload)

    [Fact]
    public void Catalog_Load_ListsValidThemes_ReportsBrokenOnes_AndIgnoresDisabledFolders()
    {
        WriteTheme("zeta", ValidThemeJson());
        WriteTheme("alpha", ValidThemeJson("#FF8800"));
        string brokenPath = WriteTheme("broken", "{ \"dark\": ");
        WriteTheme("_disabled", ValidThemeJson());
        WriteTheme(".hidden", ValidThemeJson());
        Directory.CreateDirectory(Path.Combine(_dir, "no-theme-file"));
        UserThemeCatalog.WriteScaffold(_dir);

        using var catalog = new UserThemeCatalog(_dir);
        IReadOnlyList<ThemeLoadIssue> issues = catalog.Load();

        Assert.Collection(
            catalog.Themes,
            t => Assert.Equal("alpha", t.Id),
            t => Assert.Equal("zeta", t.Id));
        Assert.Equal("#FF8800", catalog.TryGet("ALPHA")!.Dark.Accent);
        ThemeLoadIssue issue = Assert.Single(issues);
        Assert.Equal("broken", issue.ThemeId);
        Assert.Equal(brokenPath, issue.FilePath);
        Assert.Contains("语法错误", issue.Format(), StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(_dir, UserThemeCatalog.ReadmeFileName)));
        Assert.True(File.Exists(Path.Combine(_dir, ThemeFileParser.SchemaFileName)));
    }

    [Fact]
    public void Catalog_Refresh_BrokenSaveKeepsLastValidVersion_UnchangedFilesStayQuiet_FixReloads()
    {
        string path = WriteTheme("mine", ValidThemeJson("#112233"));
        using var catalog = new UserThemeCatalog(_dir);
        Assert.Empty(catalog.Load());

        var changes = new List<IReadOnlyList<ThemeDefinition>>();
        var failures = new List<ThemeLoadIssue>();
        catalog.ThemesChanged += changes.Add;
        catalog.ThemeLoadFailed += failures.Add;
        // A misbehaving subscriber must not break reloads (crash isolation on the timer thread).
        catalog.ThemesChanged += _ => throw new InvalidOperationException("subscriber bug");

        File.WriteAllText(path, ValidThemeJson("#112233").Replace("\"accent\"", "\"accentTypo\"", StringComparison.Ordinal));
        catalog.Refresh();

        ThemeLoadIssue failure = Assert.Single(failures);
        Assert.Contains("缺少必备 Token：accent", failure.Message, StringComparison.Ordinal);
        Assert.Empty(changes);
        Assert.Equal("#112233", catalog.TryGet("mine")!.Dark.Accent); // last valid version still served

        catalog.Refresh(); // nothing changed on disk → no duplicate banner
        Assert.Single(failures);
        Assert.Empty(changes);

        File.WriteAllText(path, ValidThemeJson("#445566"));
        catalog.Refresh();

        IReadOnlyList<ThemeDefinition> reloaded = Assert.Single(changes);
        Assert.Equal("#445566", Assert.Single(reloaded).Dark.Accent);
        Assert.Single(failures);

        Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        catalog.Refresh();
        Assert.Equal(2, changes.Count);
        Assert.Empty(changes[^1]);
        Assert.Empty(catalog.Themes);
    }

    [Fact]
    public async Task Catalog_Watcher_HotReloadsDebouncedEdits_AndReportsBrokenSaves()
    {
        string path = WriteTheme("live", ValidThemeJson("#112233"));
        using var catalog = new UserThemeCatalog(_dir);
        Assert.Empty(catalog.Load());

        var changed = new List<IReadOnlyList<ThemeDefinition>>();
        var failed = new List<ThemeLoadIssue>();
        using var changedSignal = new SemaphoreSlim(0);
        using var failedSignal = new SemaphoreSlim(0);
        catalog.ThemesChanged += t => { lock (changed) changed.Add(t); changedSignal.Release(); };
        catalog.ThemeLoadFailed += i => { lock (failed) failed.Add(i); failedSignal.Release(); };
        catalog.StartWatching();

        // Re-saving identical content (editor double save / touch) must not echo a reload.
        File.WriteAllText(path, ValidThemeJson("#112233"));
        Assert.False(await changedSignal.WaitAsync(TimeSpan.FromMilliseconds(800)));

        File.WriteAllText(path, ValidThemeJson("#ABCDEF"));
        Assert.True(await changedSignal.WaitAsync(TimeSpan.FromSeconds(5)), "theme edit was not hot-reloaded");
        lock (changed) Assert.Equal("#ABCDEF", Assert.Single(changed[^1]).Dark.Accent);

        File.WriteAllText(path, "{ \"dark\": { oops");
        Assert.True(await failedSignal.WaitAsync(TimeSpan.FromSeconds(5)), "broken theme.json was not reported");
        lock (failed) Assert.Contains("语法错误", failed[^1].Message, StringComparison.Ordinal);
        Assert.Equal("#ABCDEF", catalog.TryGet("live")!.Dark.Accent);

        WriteTheme("added", ValidThemeJson());
        Assert.True(await changedSignal.WaitAsync(TimeSpan.FromSeconds(5)), "new theme folder was not picked up");
        Assert.NotNull(catalog.TryGet("added"));
    }

    // ------------------------------------------------------------------ brush instantiation & atomic apply (App)

    [Fact]
    public void ResourceBuilder_BuildsEveryBuiltInAndParsedUserTheme()
    {
        foreach (ThemeDefinition builtIn in BuiltInThemes.All)
        {
            Assert.True(ThemeResourceBuilder.TryValidate(builtIn, out string? error), error);
        }

        ThemeDefinition user = ThemeFileParser.Parse(SpecExampleJson, "my-glass").Theme!;
        Assert.True(ThemeResourceBuilder.TryValidate(user, out _));

        ResourceDictionary dict = ThemeResourceBuilder.Build(user.Dark, isDark: true);
        Assert.Equal(Color.FromArgb(0x66, 0x18, 0x1A, 0x20), BrushColor(dict, "SfWindowBgBrush"));
        Assert.Equal(Color.FromRgb(0x60, 0xCD, 0xFF), BrushColor(dict, "SfAccentBrush"));
        var sheen = (LinearGradientBrush)dict["SfSpecularSheenBrush"];
        Assert.Equal(Color.FromArgb(0x77, 0xFF, 0xFF, 0xFF), sheen.GradientStops[1].Color);
    }

    [Fact]
    public void ResourceBuilder_LogoBrushesFollowAppearanceAndThemeColors()
    {
        ThemeDefinition theme = BuiltInThemes.GetById(BuiltInThemes.DefaultThemeId);

        ResourceDictionary light = ThemeResourceBuilder.Build(theme.Light, isDark: false);
        ResourceDictionary dark = ThemeResourceBuilder.Build(theme.Dark, isDark: true);

        Assert.Equal(BrushColor(light, "SfTextPrimaryBrush"), BrushColor(light, "SfLogoInkBrush"));
        Assert.Equal(BrushColor(dark, "SfTextPrimaryBrush"), BrushColor(dark, "SfLogoInkBrush"));
        Assert.Equal(BrushColor(dark, "SfAccentBrush"), BrushColor(dark, "SfLogoGlintBrush"));
        Assert.Equal(Colors.White, ((LinearGradientBrush)light["SfLogoTileBrush"]).GradientStops[0].Color);
        Assert.Equal(Color.FromRgb(0x1D, 0x26, 0x38), ((LinearGradientBrush)dark["SfLogoTileBrush"]).GradientStops[0].Color);
        Assert.IsType<LinearGradientBrush>(dark["SfLogoEdgeBrush"]);
    }

    [Fact]
    public void ThemeManager_UnbuildableThemeUpdate_KeepsLiveResourcesAndLastValidVersion()
    {
        using var manager = new ThemeManager(Dispatcher.CurrentDispatcher);
        var failures = new List<string>();
        manager.ThemeApplyFailed += failures.Add;

        manager.SetTheme(BuiltInThemes.DefaultThemeId, ThemeColorMode.Dark);
        ThemeDefinition good = ThemeFileParser.Parse(ValidThemeJson("#112233"), "mine").Theme!;
        Assert.False(manager.SetUserThemes([good])); // not requested yet → nothing to apply
        manager.SetTheme("mine", ThemeColorMode.Dark);
        Assert.Equal("mine", manager.CurrentThemeId);
        ResourceDictionary live = manager.ActiveResources!;
        Assert.Equal(Color.FromRgb(0x11, 0x22, 0x33), BrushColor(live, "SfAccentBrush"));

        // Passed text validation upstream but WPF cannot build it: must be rejected before any swap.
        ThemeDefinition unbuildable = good with { Dark = good.Dark with { Accent = "#ZZ112233" } };
        Assert.False(manager.SetUserThemes([unbuildable]));

        Assert.Contains("画刷无法创建", Assert.Single(failures), StringComparison.Ordinal);
        Assert.Same(live, manager.ActiveResources);
        Assert.Equal(good, manager.ActiveTheme);
        Assert.Equal(good, Assert.Single(manager.UserThemes));

        // A valid edit of the active theme is swapped in.
        ThemeDefinition edited = ThemeFileParser.Parse(ValidThemeJson("#445566"), "mine").Theme!;
        Assert.True(manager.SetUserThemes([edited]));
        Assert.NotSame(live, manager.ActiveResources);
        Assert.Equal(Color.FromRgb(0x44, 0x55, 0x66), BrushColor(manager.ActiveResources!, "SfAccentBrush"));
    }

    [Fact]
    public void ThemeManager_MissingRequestedTheme_FallsBackOnceAndAppliesWhenItAppears()
    {
        using var manager = new ThemeManager(Dispatcher.CurrentDispatcher);
        var failures = new List<string>();
        manager.ThemeApplyFailed += failures.Add;

        manager.SetTheme("later", ThemeColorMode.Light);
        Assert.Equal(BuiltInThemes.DefaultThemeId, manager.CurrentThemeId);
        Assert.Equal("later", manager.RequestedThemeId);
        Assert.NotNull(manager.ActiveResources); // never blank
        Assert.Contains("later", Assert.Single(failures), StringComparison.Ordinal);

        manager.SetTheme("later", ThemeColorMode.Light); // e.g. an unrelated settings change re-applies
        Assert.Single(failures);

        ThemeDefinition later = ThemeFileParser.Parse("{ \"light\": " + ValidPalette() + " }", "later").Theme!;
        Assert.True(manager.SetUserThemes([later]));
        Assert.Equal("later", manager.CurrentThemeId);
        Assert.Contains(manager.AvailableThemes, t => t.Id == "later" && t.IsUserDefined);

        // The folder disappears (e.g. an editor's delete+rename save): keep rendering it, no flash to default.
        ResourceDictionary live = manager.ActiveResources!;
        Assert.False(manager.SetUserThemes([]));
        Assert.Equal("later", manager.CurrentThemeId);
        Assert.Same(live, manager.ActiveResources);
    }

    [Fact]
    public void Settings_KeepCustomThemeIds_AndCanonicalizeBuiltInIds()
    {
        string path = Path.Combine(_dir, "settings.jsonc");
        using var store = new AppSettingsStore(path);
        AppSettings settings = store.Load();

        store.Save(settings with { ThemeId = "my-glass" });
        Assert.Equal("my-glass", store.Load().ThemeId);

        store.Save(settings with { ThemeId = "  LIQUID-GLASS " });
        Assert.Equal("liquid-glass", store.Load().ThemeId);

        store.Save(settings with { ThemeId = "   " });
        Assert.Equal(BuiltInThemes.DefaultThemeId, store.Load().ThemeId);
    }

    private static void AssertValidHex(string hex)
    {
        object converted = ColorConverter.ConvertFromString(hex);
        Assert.IsType<Color>(converted);
    }
}
