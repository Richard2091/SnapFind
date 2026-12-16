using System.Diagnostics;
using System.Runtime.Loader;
using System.Text;
using SnapFind.Core.Frecency;
using SnapFind.Core.Plugins;
using SnapFind.Core.Search;
using SnapFind.Plugins.Calc;
using SnapFind.Plugins.SystemCommands;
using SnapFind.PluginSdk;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class PluginSystemTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"SnapFind_Plugins_{Guid.NewGuid():N}");

    public PluginSystemTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // DLLs loaded into a (non-collectible) PluginLoadContext stay locked until the test process exits.
        }
    }

    private sealed class FakeServices : IPluginHostServices
    {
        public List<string> Copied { get; } = [];
        public List<Uri> Opened { get; } = [];
        public void CopyText(string text) => Copied.Add(text);
        public void OpenUrl(Uri url) => Opened.Add(url);
    }

    private sealed class NullContext : IPluginContext
    {
        public string AppDataDirectory => Path.GetTempPath();
        public void LogInfo(string message) { }
        public void LogError(string message, Exception? exception = null) { }
    }

    private sealed class RecordingTriggerPlugin(string trigger) : ISnapFindPlugin
    {
        public List<SearchQuery> Queries { get; } = [];
        public PluginMetadata Metadata { get; } = new("test.trigger", "Trigger", new Version(1, 0, 0), [trigger]);
        public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([new("plugin:test:1", $"结果 {query.QueryText}", "sub", 900, "script")]);
        }
        public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ContextAction>>([]);
        public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private string CreatePluginDir(string name, string? manifestJson = null)
    {
        string dir = Path.Combine(_root, "plugins", name);
        Directory.CreateDirectory(dir);
        if (manifestJson is not null)
        {
            File.WriteAllText(Path.Combine(dir, PluginManifest.FileName), manifestJson);
        }

        return dir;
    }

    private static string? FindOnPath(string exe)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim(), exe);
                // Skip the Microsoft Store alias stub: it may open the Store instead of running Python.
                if (File.Exists(candidate) && !candidate.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ manifest & trigger

    [Fact]
    public void Manifest_ParsesScriptPlugin_ClampsTimeout_AndRejectsUnsafeOrUnsupportedDeclarations()
    {
        string dir = CreatePluginDir("gh-search");
        PluginManifest m = PluginManifest.Parse("""
            // comments and trailing commas are fine
            { "id": "gh-search", "name": "GitHub", "trigger": "gh", "command": "python", "args": ["main.py"], "timeoutMs": 99999, }
            """, dir);
        Assert.Equal(PluginKind.Script, m.Kind);
        Assert.Equal("gh", m.Trigger);
        Assert.Equal(["main.py"], m.Args);
        Assert.Equal(PluginManifest.MaxScriptTimeoutMs, m.TimeoutMs);

        Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "type": "script", "command": "python" }""", dir));
        Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "trigger": "gh", "command": "x", "mode": "persistent" }""", dir));
        Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "trigger": "folder", "command": "x" }""", dir));
        Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "trigger": "g h", "command": "x" }""", dir));
        Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "type": "dll", "assembly": "..\\evil.dll" }""", dir));
        Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("""{ "id": "bad id!", "type": "dll" }""", dir));
        Assert.Throws<PluginManifestException>(() => PluginManifest.Parse("{ broken", dir));
    }

    [Theory]
    [InlineData("gh snapfind", true, "gh", "snapfind")]
    [InlineData("  GH   中文 查询 ", true, "gh", "中文 查询")]
    [InlineData("gh ", true, "gh", "")]
    [InlineData("gh", false, "", "")]
    [InlineData("ghost", false, "", "")]
    [InlineData("readme gh x", false, "", "")]
    public void TriggerMatcher_RequiresWhitespaceAfterWordTriggers(string raw, bool expected, string trigger, string rest)
    {
        bool matched = PluginTriggerMatcher.TryMatch(["gh"], raw, out string t, out string r);
        Assert.Equal(expected, matched);
        Assert.Equal(trigger, t);
        Assert.Equal(rest, r);
    }

    [Fact]
    public void TriggerMatcher_SymbolTriggersMatchAsPlainPrefix()
    {
        Assert.True(PluginTriggerMatcher.TryMatch(["="], "=1+2", out _, out string rest));
        Assert.Equal("1+2", rest);
    }

    // ------------------------------------------------------------------ script host

    [Fact]
    public async Task ScriptHost_ReadsUtf8Response_AndOnlyRunsWhenTriggered()
    {
        string dir = CreatePluginDir("cmd-demo");
        File.WriteAllText(Path.Combine(dir, "resp.json"), """
            {"items":[{"id":"r1","title":"中文标题 ✓","subtitle":"副标题","score":900,"exec":{"kind":"copyText","target":"复制内容"}}]}
            """, new UTF8Encoding(false));

        var manifest = PluginManifest.Parse("""
            { "id": "cmd-demo", "trigger": "cd", "command": "cmd.exe", "args": ["/d", "/c", "type resp.json"] }
            """, dir);
        var services = new FakeServices();
        var host = new ScriptPluginHost(manifest, services);

        var sw = Stopwatch.StartNew();
        Assert.Empty(await host.QueryAsync(new SearchQuery("cdrom", "cdrom")));
        Assert.True(sw.ElapsedMilliseconds < ScriptPluginHost.DebounceMs, "un-triggered queries must not debounce or spawn");

        IReadOnlyList<SearchResultItem> items = await host.QueryAsync(new SearchQuery("cd 中文", "中文"));
        SearchResultItem item = Assert.Single(items);
        Assert.Equal("中文标题 ✓", item.Title);
        Assert.Equal("副标题", item.Subtitle);
        Assert.Equal(900, item.BaseScore);
        Assert.Equal("plugin:cmd-demo:r1", item.ItemKey);

        await host.ExecuteAsync(item, null);
        Assert.Equal(["复制内容"], services.Copied);
    }

    [Fact]
    public async Task ScriptHost_PythonEchoesChineseQueryThroughStdinAndStdout()
    {
        string? python = FindOnPath("python.exe");
        if (python is null)
        {
            return; // Python is optional on CI machines.
        }

        string dir = CreatePluginDir("py-echo");
        File.WriteAllText(Path.Combine(dir, "main.py"), """
            import json, sys
            req = json.loads(sys.stdin.readline())
            print("debug line that is not JSON")
            print(json.dumps({"id": req["id"], "items": [{"id": "1", "title": "你好 " + req["query"], "subtitle": req["trigger"]}]}, ensure_ascii=False))
            """);
        var manifest = PluginManifest.Parse($$"""
            { "id": "py-echo", "trigger": "py", "command": {{System.Text.Json.JsonSerializer.Serialize(python)}}, "args": ["main.py"] }
            """, dir);
        var host = new ScriptPluginHost(manifest, new FakeServices());

        IReadOnlyList<SearchResultItem> items = await host.QueryAsync(new SearchQuery("py 中文 測試", "中文 測試"));
        SearchResultItem item = Assert.Single(items);
        Assert.Equal("你好 中文 測試", item.Title);
        Assert.Equal("py", item.Subtitle);
    }

    [Fact]
    public async Task ScriptRunner_KillsHungProcessTreeWithinBudget()
    {
        string dir = CreatePluginDir("hang");
        var psi = ScriptProcessRunner.CreateStartInfo("cmd.exe", ["/d", "/c", "ping -n 30 127.0.0.1 >nul"], dir);

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            ScriptProcessRunner.RunAsync(psi, "{}", TimeSpan.FromMilliseconds(600), CancellationToken.None));
        Assert.True(sw.ElapsedMilliseconds < 3000, $"timeout took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task ScriptRunner_DrainsLargeStderrWithoutDeadlock()
    {
        string dir = CreatePluginDir("chatty");
        File.WriteAllText(Path.Combine(dir, "noise.txt"), new string('x', 256 * 1024));
        File.WriteAllText(Path.Combine(dir, "resp.json"), """{"items":[]}""");
        var psi = ScriptProcessRunner.CreateStartInfo("cmd.exe", ["/d", "/c", "type noise.txt 1>&2 & type resp.json"], dir);

        ScriptRunResult result = await ScriptProcessRunner.RunAsync(psi, "{}", TimeSpan.FromMilliseconds(1500), CancellationToken.None);
        Assert.Contains("\"items\"", result.StandardOutput, StringComparison.Ordinal);
        Assert.NotEmpty(result.StandardErrorTail);
    }

    [Fact]
    public async Task ScriptHost_OpenUrl_AllowsOnlyHttpAndHttps()
    {
        string dir = CreatePluginDir("urls");
        File.WriteAllText(Path.Combine(dir, "resp.json"), """
            {"items":[
              {"id":"ok","title":"ok","exec":{"kind":"openUrl","target":"https://example.com/a b"}},
              {"id":"file","title":"file","exec":{"kind":"openUrl","target":"file:///C:/Windows/System32/calc.exe"}},
              {"id":"cmd","title":"cmd","exec":{"kind":"openUrl","target":"calc.exe"}}
            ]}
            """);
        var manifest = PluginManifest.Parse("""{ "id": "urls", "trigger": "u", "command": "cmd.exe", "args": ["/d", "/c", "type resp.json"] }""", dir);
        var services = new FakeServices();
        var host = new ScriptPluginHost(manifest, services);

        IReadOnlyList<SearchResultItem> items = await host.QueryAsync(new SearchQuery("u x", "x"));
        Assert.Equal(3, items.Count);

        await host.ExecuteAsync(items.Single(i => i.Title == "ok"), null);
        Assert.Equal("https://example.com/a%20b", Assert.Single(services.Opened).AbsoluteUri);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ExecuteAsync(items.Single(i => i.Title == "file"), null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.ExecuteAsync(items.Single(i => i.Title == "cmd"), null));
        Assert.Single(services.Opened);
    }

    [Fact]
    public void PowerShellWrapper_InjectsUtf8PrefixAndAbsoluteScriptPath()
    {
        IReadOnlyList<string> args = ScriptProcessRunner.WrapPowerShellUtf8(["-ExecutionPolicy", "Bypass", "-File", "main.ps1", "x'y"], @"C:\plugins\ps");
        Assert.Contains("-NoProfile", args);
        Assert.Contains("-ExecutionPolicy", args);
        Assert.Equal("-Command", args[^2]);
        Assert.Contains("UTF8Encoding", args[^1], StringComparison.Ordinal);
        Assert.Contains(@"& 'C:\plugins\ps\main.ps1' 'x''y'", args[^1], StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ loader

    [Fact]
    public async Task Loader_IsolatesDllPluginsInOwnLoadContext_AndReportsEachFolder()
    {
        string calcDll = typeof(CalcPlugin).Assembly.Location;
        string dllDir = CreatePluginDir("SnapFind.Plugin.Calc");
        File.Copy(calcDll, Path.Combine(dllDir, "SnapFind.Plugin.Calc.dll"));

        CreatePluginDir("broken", "{ not json");
        CreatePluginDir("no-files");
        CreatePluginDir("_template", """{ "trigger": "zz", "command": "x" }""");
        string scriptDir = CreatePluginDir("echo", """{ "id": "echo", "trigger": "ec", "command": "cmd.exe" }""");
        CreatePluginDir("zz-dup-trigger", """{ "id": "echo2", "trigger": "ec", "command": "cmd.exe" }""");
        CreatePluginDir("off", """{ "id": "off", "trigger": "of", "command": "cmd.exe" }""");

        await using ExtensionPluginSet set = await ExtensionPluginLoader.LoadAsync(
            Path.Combine(_root, "plugins"),
            new NullContext(),
            new FakeServices(),
            disabledIds: ["off"],
            triggerOverrides: new Dictionary<string, string> { ["snapfind.calc"] = "calc" },
            reservedIds: []);

        Assert.True(set.Plugins.Count == 2, string.Join(Environment.NewLine, set.FormatDiagnostics()));

        ISnapFindPlugin calc = set.Plugins.Single(p => p.Metadata.Id == "snapfind.calc");
        var wrapper = Assert.IsType<TriggerOverridePlugin>(calc);
        Assert.Equal(["calc"], calc.Metadata.TriggerKeywords);
        AssemblyLoadContext? alc = AssemblyLoadContext.GetLoadContext(wrapper.Inner.GetType().Assembly);
        Assert.IsType<PluginLoadContext>(alc);
        Assert.NotSame(typeof(CalcPlugin), wrapper.Inner.GetType()); // separate copy, shared SDK contract

        IReadOnlyList<SearchResultItem> calcHits = await calc.QueryAsync(new SearchQuery("calc 1+2", "1+2"));
        Assert.Equal("3", Assert.Single(calcHits).Title);

        var script = Assert.IsType<ScriptPluginHost>(set.Plugins.Single(p => p.Metadata.Id == "echo"));
        Assert.Equal("ec", script.Trigger);

        Assert.Equal(PluginLoadState.Failed, set.Reports.Single(r => r.Id == "broken").State);
        Assert.Equal(PluginLoadState.Failed, set.Reports.Single(r => r.Id == "no-files").State);
        Assert.Equal(PluginLoadState.Failed, set.Reports.Single(r => r.Id == "echo2").State);
        Assert.Equal(PluginLoadState.Disabled, set.Reports.Single(r => r.Id == "off").State);
        Assert.DoesNotContain(set.Reports, r => r.Directory.EndsWith("_template", StringComparison.Ordinal));
        Assert.Contains(set.FormatDiagnostics(), l => l.Contains("[Loaded] echo (script)", StringComparison.Ordinal));
        Assert.True(Directory.Exists(scriptDir));
    }

    [Fact]
    public async Task Loader_RejectsIdsTakenByBuiltIns()
    {
        string dllDir = CreatePluginDir("SnapFind.Plugin.Calc");
        File.Copy(typeof(CalcPlugin).Assembly.Location, Path.Combine(dllDir, "SnapFind.Plugin.Calc.dll"));

        await using ExtensionPluginSet set = await ExtensionPluginLoader.LoadAsync(
            Path.Combine(_root, "plugins"), new NullContext(), new FakeServices(), [], new Dictionary<string, string>(), ["snapfind.calc"]);

        Assert.Empty(set.Plugins);
        Assert.Equal(PluginLoadState.Failed, Assert.Single(set.Reports).State);
    }

    [Fact]
    public async Task Loader_DisablesFileTypes_AndMalformedOptionalRulesDoNotDisableScript()
    {
        CreatePluginDir("design", """
            { "type":"fileTypes","fileTypes":[{"id":"photo","label":"照片","extensions":[".jpg"]}] }
            """);
        CreatePluginDir("script", """
            { "command":"unused","trigger":"sample","fileTypes":"invalid" }
            """);
        await using ExtensionPluginSet set = await ExtensionPluginLoader.LoadAsync(
            Path.Combine(_root, "plugins"), new NullContext(), new FakeServices(), ["design"], new Dictionary<string, string>(), []);

        Assert.Equal("script", Assert.Single(set.Plugins).Metadata.Id);
        Assert.Equal(0, set.ResultTypes.Count);
        Assert.Contains(set.Reports, r => r.Id == "design" && r.State == PluginLoadState.Disabled);
        Assert.Contains(set.Reports, r => r.Id == "script" && r.State == PluginLoadState.Loaded
            && r.Message!.Contains("文件类型", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CommonTools_SkipDisabledOrConflictingDeclarationsAndNeverQueryScriptsWhileSearching()
    {
        CreatePluginDir("a", """
            {"name":"示例甲","trigger":"tool","command":"unused","tools":[
                {"id":"copy","name":"复制文本","aliases":["xt","xtcopy"]},
                {"id":"admin","name":"冲突","aliases":["CMDA"]},
                {"id":"copy","name":"重复标识","aliases":["other"]},
                {"id":"bad","name":"保留命令","aliases":["quit"]},
                {"id":"unsafe","name":"非法别名","aliases":["x y"]},
                {"id":"bad:id","name":"非法标识","aliases":["badid"]}]}
            """);
        CreatePluginDir("b", """
            {"name":"示例乙","trigger":"next","command":"unused","tools":[
                {"id":"dup","name":"重复别名","aliases":["XT"]},
                {"id":"copy","name":"独立工具","aliases":["xcopy2"]}]}
            """);
        CreatePluginDir("off", """
            {"name":"停用","trigger":"off","command":"unused","tools":[{"id":"off","name":"停用","aliases":["offtool"]}]}
            """);
        CreatePluginDir("old", """{"name":"旧插件","trigger":"old","command":"unused"}""");
        CreatePluginDir("invalid", """{"trigger":"keep","command":"unused","tools":false}""");
        await using ExtensionPluginSet set = await ExtensionPluginLoader.LoadAsync(
            Path.Combine(_root, "plugins"), new NullContext(), new FakeServices(), ["off"], new Dictionary<string, string>(), []);
        Assert.Equal(4, set.Plugins.Count);
        Assert.Equal(["plugin:a:copy", "plugin:b:copy"], set.CommonTools.Tools
            .Where(tool => tool.PluginName is not null).Select(tool => tool.Id));
        Assert.Contains(set.Reports, report => report.Id == "invalid" && report.Message!.Contains("常用工具", StringComparison.Ordinal));

        IReadOnlyList<string> disabled = [];
        await using var system = new SystemCommandsPlugin(() => disabled, () => set.CommonTools);
        await using var history = new FrecencyStore(Path.Combine(_root, "history.db"));
        var search = new SearchOrchestrator(history, null, [system], set.Plugins);
        async Task<IReadOnlyList<UnifiedSearchItem>> Find(string query)
        {
            var batches = new List<SearchBatchResult>();
            await search.SearchProgressiveAsync(query, batches.Add, CancellationToken.None);
            return batches[^1].Items;
        }
        var hit = Assert.Single(await Find("XT"));
        Assert.Equal("sys:tool:plugin:a:copy", hit.ItemKey);
        Assert.Equal(hit.ItemKey, Assert.Single(await Find(">xtcopy")).ItemKey);
        Assert.Equal("sys:tool:cmda", Assert.Single(await Find("cmda")).ItemKey);
        Assert.Empty(await Find("xt additional"));
        Assert.Empty(await Find("offtool"));
        Assert.All(set.Plugins, plugin => Assert.Null(Assert.IsType<ScriptPluginHost>(plugin).LastError));
        disabled = ["plugin:a:copy"];
        Assert.Empty(await Find("xt"));
        Assert.Empty(await Find(">xtcopy"));
        Assert.Single(await Find("xcopy2"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => system.ExecuteAsync(hit.PluginPayload!, null));
    }

    [Fact]
    public async Task Samples_LoadAndAnswerEndToEnd()
    {
        string repoRoot = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repoRoot, "SnapFind.sln")))
        {
            repoRoot = Path.GetDirectoryName(repoRoot) ?? throw new InvalidOperationException("repo root not found");
        }

        var services = new FakeServices();
        await using ExtensionPluginSet set = await ExtensionPluginLoader.LoadAsync(
            Path.Combine(repoRoot, "samples", "plugins"), new NullContext(), services, [], new Dictionary<string, string>(), []);
        Assert.True(set.Reports.All(r => r.State == PluginLoadState.Loaded), string.Join(Environment.NewLine, set.FormatDiagnostics()));
        Assert.Equal(new ResultType("type:design:artwork", "设计稿"),
            set.ResultTypes.Resolve(new UnifiedSearchItem("海报.PSD", "海报.PSD", "", false, 0, "file", [])));

        // PowerShell 5.1 sample: exercises the -File → -Command UTF-8 rewrite and a BOM-encoded script.
        var guid = (ScriptPluginHost)set.Plugins.Single(p => p.Metadata.Id == "guid");
        IReadOnlyList<SearchResultItem> guids = await guid.QueryAsync(new SearchQuery("guid ", string.Empty));
        Assert.True(guids.Count == 4, guid.LastError);
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-", guids[0].Title);
        Assert.Contains("标准格式（小写）", guids[0].Subtitle, StringComparison.Ordinal);
        await using var system = new SystemCommandsPlugin(registry: () => set.CommonTools);
        var tool = Assert.Single(await system.QueryAsync(new SearchQuery("newid", "newid")));
        Assert.Equal("sys:tool:plugin:guid:lower", tool.ItemKey);
        Assert.Empty(services.Copied);
        await system.ExecuteAsync(tool, null);
        Assert.True(Guid.TryParseExact(Assert.Single(services.Copied), "D", out _));
        Assert.True(guid.CanExecute(guids[0]));

        if (FindOnPath("py.exe") is null)
        {
            return;
        }

        var web = (ScriptPluginHost)set.Plugins.Single(p => p.Metadata.Id == "web-search");
        IReadOnlyList<SearchResultItem> hint = await web.QueryAsync(new SearchQuery("ws ", string.Empty));
        Assert.False(web.CanExecute(Assert.Single(hint)), "hint rows must be informational");

        IReadOnlyList<SearchResultItem> hits = await web.QueryAsync(new SearchQuery("ws 插件 系统", "插件 系统"));
        Assert.True(hits.Count == 5, web.LastError);
        Assert.Equal("在必应中搜索：插件 系统", hits[0].Title);
        Assert.All(hits, h => Assert.True(web.CanExecute(h)));
    }

    // ------------------------------------------------------------------ orchestrator trigger mode

    [Fact]
    public async Task Orchestrator_TriggeredPluginsAnswerOnlyTheirPrefix_AndDelegateExecution()
    {
        string dbPath = Path.Combine(_root, "frecency.db");
        await using var frecency = new FrecencyStore(dbPath);
        await frecency.InitializeAsync();

        var plugin = new RecordingTriggerPlugin("gh");
        var orchestrator = new SearchOrchestrator(frecency, ipcClient: null, builtInPlugins: []);
        orchestrator.SetExtensionPlugins([plugin]);

        var batches = new List<SearchBatchResult>();
        await orchestrator.SearchProgressiveAsync("ghost readme", batches.Add, CancellationToken.None);
        Assert.Empty(plugin.Queries);

        batches.Clear();
        await orchestrator.SearchProgressiveAsync("gh 中文", batches.Add, CancellationToken.None);
        SearchQuery q = Assert.Single(plugin.Queries);
        Assert.Equal("中文", q.QueryText);
        Assert.Equal("gh", q.TriggerKeyword);

        SearchBatchResult batch = Assert.Single(batches);
        Assert.True(batch.IsFinal);
        UnifiedSearchItem item = Assert.Single(batch.Items);
        Assert.True(item.DelegatesExecution);
        Assert.Same(plugin, item.OwnerPlugin);
    }
}
