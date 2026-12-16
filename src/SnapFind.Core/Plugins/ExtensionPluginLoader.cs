using System.Globalization;
using System.Reflection;
using SnapFind.PluginSdk;

namespace SnapFind.Core.Plugins;

public enum PluginLoadState
{
    Loaded = 0,
    Disabled = 1,
    Failed = 2
}

public sealed record PluginLoadReport(
    string Id,
    string Name,
    PluginKind Kind,
    string Directory,
    PluginLoadState State,
    string? Trigger = null,
    string? Message = null)
{
    public string Format()
    {
        string kind = Kind switch { PluginKind.Script => "script", PluginKind.FileTypes => "文件类型", _ => "dll" };
        string trigger = string.IsNullOrEmpty(Trigger) ? string.Empty : $" trigger=\"{Trigger}\"";
        string message = string.IsNullOrEmpty(Message) ? string.Empty : $" · {Message}";
        return string.Create(CultureInfo.InvariantCulture, $"[{State}] {Id} ({kind}){trigger}{message}");
    }
}

/// <summary>
/// Loaded third-party plugins plus a per-folder report for <c>&gt;diag</c>. Disposing tears every plugin down.
/// </summary>
public sealed class ExtensionPluginSet : IAsyncDisposable
{
    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(2);

    public ExtensionPluginSet(string pluginsDirectory, IReadOnlyList<ISnapFindPlugin> plugins, IReadOnlyList<PluginLoadReport> reports)
    {
        PluginsDirectory = pluginsDirectory;
        Plugins = plugins;
        Reports = reports;
    }

    public static ExtensionPluginSet Empty(string pluginsDirectory) => new(pluginsDirectory, [], []);

    public string PluginsDirectory { get; }
    public IReadOnlyList<ISnapFindPlugin> Plugins { get; }
    public IReadOnlyList<PluginLoadReport> Reports { get; }
    public ResultTypeRegistry ResultTypes { get; init; } = new();
    public CommonToolRegistry CommonTools { get; init; } = new();

    public IReadOnlyList<string> FormatDiagnostics()
    {
        var lines = new List<string> { $"Directory: {PluginsDirectory}" };
        lines.AddRange(Reports.Select(r => r.Format()));
        return lines;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (ISnapFindPlugin plugin in Plugins)
        {
            try
            {
                await plugin.DisposeAsync().AsTask().WaitAsync(DisposeTimeout).ConfigureAwait(false);
            }
            catch
            {
                // A misbehaving plugin must never block shutdown.
            }
        }
    }
}

/// <summary>
/// Scans <c>plugins/&lt;plugin-id&gt;/</c>: C# DLL plugins load into their own <see cref="PluginLoadContext"/>,
/// script plugins are wrapped by <see cref="ScriptPluginHost"/>. Every failure is isolated per folder.
/// Changes take effect after restart (runtime hot unload is a v1.1 feature).
/// </summary>
public static class ExtensionPluginLoader
{
    private static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(3);

    private const string ReadmeText = """
        # SnapFind 插件目录

        每个插件放在独立子目录 `plugins/<插件 ID>/` 中，修改后重启 SnapFind 生效。
        以 `.` 或 `_` 开头的子目录会被忽略；输入 `>diag` 可查看每个插件的加载状态。

        ## C# DLL 插件
        引用 `SnapFind.PluginSdk`，实现 `ISnapFindPlugin`（含 `IAsyncDisposable`）。
        放入 `plugins/<id>/<id>.dll`（或在 plugin.json 中写 `{ "type": "dll", "assembly": "My.dll" }`）。
        插件在独立 AssemblyLoadContext 中加载，私有依赖放在同一目录即可。

        ## 脚本插件（oneshot，仅前缀触发）
        `plugin.json` 示例：

            {
              "id": "gh-search",
              "name": "GitHub 搜索",
              "trigger": "gh",
              "command": "py",
              "args": ["-3", "main.py"]
            }

        建议用 Python 启动器 `py -3`：直接写 `python` 可能命中 Microsoft Store 的占位别名而无法运行。

        输入 `gh 关键词` 时，SnapFind 启动一次脚本，向 stdin 写入一行 JSON：
        `{ "id": 1, "type": "query", "trigger": "gh", "query": "关键词", "scopePath": null }`
        脚本向 stdout 输出 JSON 后退出：
        `{ "id": 1, "items": [ { "id": "r1", "title": "标题", "subtitle": "说明", "score": 900,
           "exec": { "kind": "openUrl", "target": "https://example.com" } } ] }`

        - exec.kind 支持 `openUrl`（仅 http/https）与 `copyText`；省略 exec 的结果仅作提示，回车不执行任何动作。
        - stdout 整体须为一个 JSON；若混有其他输出，则只解析最后一行。调试信息建议写到 stderr。
        - 全程 UTF-8（已注入 PYTHONUTF8=1）；超过 1500 ms 未返回会被强制终止。
        - PowerShell 脚本请使用 `"command": "powershell", "args": ["-File", "main.ps1"]`，宿主会自动切换 UTF-8 控制台编码；Windows PowerShell 5.1 下含中文的 .ps1 须保存为“UTF-8 带 BOM”。
        - 在 settings.jsonc 的 `plugins.disabled` / `plugins.triggerOverrides` 中可停用插件或改触发词。
        """;

    public static void WriteReadmeIfMissing(string pluginsDirectory)
    {
        try
        {
            Directory.CreateDirectory(pluginsDirectory);
            string path = Path.Combine(pluginsDirectory, "README.md");
            if (!File.Exists(path))
            {
                File.WriteAllText(path, ReadmeText.ReplaceLineEndings("\r\n"));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Documentation only.
        }
    }

    public static async Task<ExtensionPluginSet> LoadAsync(
        string pluginsDirectory,
        IPluginContext context,
        IPluginHostServices services,
        IReadOnlyCollection<string> disabledIds,
        IReadOnlyDictionary<string, string> triggerOverrides,
        IReadOnlyCollection<string> reservedIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(disabledIds);
        ArgumentNullException.ThrowIfNull(triggerOverrides);
        ArgumentNullException.ThrowIfNull(reservedIds);

        if (!Directory.Exists(pluginsDirectory))
        {
            return ExtensionPluginSet.Empty(pluginsDirectory);
        }

        var disabled = new HashSet<string>(disabledIds, StringComparer.OrdinalIgnoreCase);
        var takenIds = new HashSet<string>(reservedIds, StringComparer.OrdinalIgnoreCase);
        var takenTriggers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var overrides = new Dictionary<string, string>(triggerOverrides, StringComparer.OrdinalIgnoreCase);
        var plugins = new List<ISnapFindPlugin>();
        var reports = new List<PluginLoadReport>();
        var resultTypes = new ResultTypeRegistry();
        var commonTools = new CommonToolRegistry();

        foreach (string dir in Directory.EnumerateDirectories(pluginsDirectory).Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string dirName = Path.GetFileName(dir);
            if (dirName.StartsWith('.') || dirName.StartsWith('_'))
            {
                continue; // ".disabled", "_template" style folders are ignored by convention.
            }

            PluginManifest manifest;
            try
            {
                if (File.Exists(Path.Combine(dir, PluginManifest.FileName)))
                {
                    manifest = PluginManifest.Load(dir);
                }
                else if (File.Exists(Path.Combine(dir, dirName + ".dll")))
                {
                    manifest = PluginManifest.ImplicitDll(dir);
                }
                else
                {
                    reports.Add(new PluginLoadReport(dirName, dirName, PluginKind.Dll, dir, PluginLoadState.Failed,
                        Message: $"缺少 {PluginManifest.FileName} 或 {dirName}.dll"));
                    continue;
                }
            }
            catch (Exception ex) when (ex is PluginManifestException or IOException or UnauthorizedAccessException)
            {
                reports.Add(new PluginLoadReport(dirName, dirName, PluginKind.Script, dir, PluginLoadState.Failed, Message: ex.Message));
                continue;
            }

            if (disabled.Contains(manifest.Id))
            {
                reports.Add(new PluginLoadReport(manifest.Id, manifest.Name, manifest.Kind, dir, PluginLoadState.Disabled, manifest.Trigger));
                continue;
            }

            if (manifest.Kind == PluginKind.FileTypes)
            {
                int before = resultTypes.Count;
                string? warning = takenIds.Add(manifest.Id)
                    ? resultTypes.Register(manifest)
                    : "插件标识已被占用";
                bool loaded = resultTypes.Count > before;
                reports.Add(new PluginLoadReport(manifest.Id, manifest.Name, manifest.Kind, dir,
                    loaded ? PluginLoadState.Loaded : PluginLoadState.Failed,
                    Message: warning ?? (loaded ? null : "没有有效的文件类型声明")));
                continue;
            }

            List<ISnapFindPlugin> created;
            try
            {
                created = manifest.Kind == PluginKind.Script
                    ? [CreateScriptPlugin(manifest, services, overrides)]
                    : CreateDllPlugins(manifest, overrides);
            }
            catch (Exception ex)
            {
                reports.Add(new PluginLoadReport(manifest.Id, manifest.Name, manifest.Kind, dir, PluginLoadState.Failed, manifest.Trigger, Unwrap(ex)));
                continue;
            }

            bool registeredTypes = false;
            foreach (ISnapFindPlugin plugin in created)
            {
                PluginMetadata meta = plugin.Metadata;
                string triggerText = string.Join(" ", meta.TriggerKeywords);

                if (!PluginManifest.IsValidId(meta.Id) || !takenIds.Add(meta.Id))
                {
                    reports.Add(new PluginLoadReport(meta.Id, meta.Name, manifest.Kind, dir, PluginLoadState.Failed, triggerText, "插件 ID 无效或与已加载插件冲突"));
                    await SafeDisposeAsync(plugin).ConfigureAwait(false);
                    continue;
                }

                if (disabled.Contains(meta.Id))
                {
                    reports.Add(new PluginLoadReport(meta.Id, meta.Name, manifest.Kind, dir, PluginLoadState.Disabled, triggerText));
                    await SafeDisposeAsync(plugin).ConfigureAwait(false);
                    continue;
                }

                string? clash = meta.TriggerKeywords.FirstOrDefault(t => !takenTriggers.Add(t));
                if (clash is not null)
                {
                    reports.Add(new PluginLoadReport(meta.Id, meta.Name, manifest.Kind, dir, PluginLoadState.Failed, triggerText, $"trigger \"{clash}\" 已被其他插件占用"));
                    await SafeDisposeAsync(plugin).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    using var initCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    initCts.CancelAfter(InitializeTimeout);
                    await plugin.InitializeAsync(context, initCts.Token).WaitAsync(initCts.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    string message = ex is OperationCanceledException ? "初始化超过 3 秒" : Unwrap(ex);
                    reports.Add(new PluginLoadReport(meta.Id, meta.Name, manifest.Kind, dir, PluginLoadState.Failed, triggerText, $"初始化失败：{message}"));
                    await SafeDisposeAsync(plugin).ConfigureAwait(false);
                    continue;
                }

                plugins.Add(plugin);
                string? typeWarning = registeredTypes ? null : resultTypes.Register(manifest);
                string? toolWarning = manifest.Tools is null ? null
                    : created.Count == 1 || string.Equals(meta.Id, manifest.Id, StringComparison.OrdinalIgnoreCase)
                        ? commonTools.Register(manifest, plugin) : "多个插件共用清单时，常用工具仅注册到与清单标识相同的插件";
                registeredTypes = true;
                reports.Add(new PluginLoadReport(meta.Id, meta.Name, manifest.Kind, dir, PluginLoadState.Loaded, triggerText,
                    string.Create(CultureInfo.InvariantCulture, $"v{meta.Version}") + (typeWarning is null ? "" : $" · {typeWarning}")
                    + (toolWarning is null ? "" : $" · {toolWarning}")));
            }
        }

        return new ExtensionPluginSet(pluginsDirectory, plugins, reports) { ResultTypes = resultTypes, CommonTools = commonTools };
    }

    private static ScriptPluginHost CreateScriptPlugin(
        PluginManifest manifest,
        IPluginHostServices services,
        Dictionary<string, string> overrides)
    {
        string? trigger = null;
        if (overrides.TryGetValue(manifest.Id, out string? requested))
        {
            if (!PluginManifest.IsValidTrigger(requested, out string? error))
            {
                throw new PluginManifestException($"settings 中的触发词覆盖无效：{error}");
            }

            trigger = requested.Trim();
        }

        return new ScriptPluginHost(manifest, services, trigger);
    }

    private static List<ISnapFindPlugin> CreateDllPlugins(PluginManifest manifest, Dictionary<string, string> overrides)
    {
        string assemblyPath = manifest.AssemblyPath!;
        if (!File.Exists(assemblyPath))
        {
            throw new FileNotFoundException($"找不到插件程序集 {manifest.AssemblyFile}");
        }

        var alc = new PluginLoadContext(assemblyPath);
        Assembly assembly = alc.LoadFromAssemblyPath(Path.GetFullPath(assemblyPath));

        Type[] candidates;
        try
        {
            candidates = assembly.GetExportedTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            throw new InvalidOperationException($"程序集类型加载失败：{ex.LoaderExceptions.FirstOrDefault()?.Message}", ex);
        }

        var result = new List<ISnapFindPlugin>();
        foreach (Type type in candidates)
        {
            if (type.IsAbstract || type.IsInterface || !typeof(ISnapFindPlugin).IsAssignableFrom(type))
            {
                continue;
            }

            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                continue;
            }

            var plugin = (ISnapFindPlugin)Activator.CreateInstance(type)!;
            if (overrides.TryGetValue(plugin.Metadata.Id, out string? trigger) && !string.IsNullOrWhiteSpace(trigger))
            {
                plugin = new TriggerOverridePlugin(plugin, trigger.Trim());
            }

            result.Add(plugin);
        }

        if (result.Count == 0)
        {
            throw new InvalidOperationException("程序集中没有带无参构造函数的公共 ISnapFindPlugin 实现（是否引用了不同版本的 SnapFind.PluginSdk？）");
        }

        return result;
    }

    private static async Task SafeDisposeAsync(ISnapFindPlugin plugin)
    {
        try
        {
            await plugin.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Isolated: a plugin failing to dispose must not affect loading the next one.
        }
    }

    private static string Unwrap(Exception ex)
        => (ex is TargetInvocationException { InnerException: { } inner } ? inner : ex).Message;
}

/// <summary>
/// Applies a <c>plugins.triggerOverrides</c> entry to a DLL plugin: the new keyword is rewritten back to the
/// plugin's own first trigger before forwarding, so plugins that parse their prefix internally keep working.
/// </summary>
public sealed class TriggerOverridePlugin : ISnapFindPlugin, IPluginQueryTimeoutPolicy
{
    private readonly ISnapFindPlugin _inner;
    private readonly string? _originalTrigger;

    public TriggerOverridePlugin(ISnapFindPlugin inner, string newTrigger)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _originalTrigger = inner.Metadata.TriggerKeywords.Count > 0 ? inner.Metadata.TriggerKeywords[0] : null;
        Metadata = inner.Metadata with { TriggerKeywords = [newTrigger] };
    }

    public ISnapFindPlugin Inner => _inner;

    public PluginMetadata Metadata { get; }

    public TimeSpan QueryTimeout => _inner is IPluginQueryTimeoutPolicy p ? p.QueryTimeout : TimeSpan.FromMilliseconds(500);

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
        => _inner.InitializeAsync(context, cancellationToken);

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!PluginTriggerMatcher.TryMatch(Metadata.TriggerKeywords, query.RawText, out _, out string remainder))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        string separator = _originalTrigger is { Length: > 0 } t && char.IsLetterOrDigit(t[^1]) ? " " : string.Empty;
        string rewritten = _originalTrigger is null ? remainder : _originalTrigger + separator + remainder;
        return _inner.QueryAsync(query with { RawText = rewritten, QueryText = remainder, TriggerKeyword = _originalTrigger }, cancellationToken);
    }

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => _inner.GetActionsAsync(item, cancellationToken);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
        => _inner.ExecuteAsync(item, action, cancellationToken);

    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}
