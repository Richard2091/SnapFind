using SnapFind.Core.Plugins;
using SnapFind.Core.Search;
using SnapFind.Core.Settings;
using SnapFind.PluginSdk;
using SnapFind.Protocol;

namespace SnapFind.Plugins.SystemCommands;

public sealed class SystemCommandsPlugin(
    Func<IReadOnlyList<string>>? disabledTools = null,
    Func<CommonToolRegistry?>? registry = null,
    Func<AppSettings>? settingsProvider = null) : ISnapFindPlugin
{
    private static readonly CommonToolDefinition[] Commands =
    [
        new("settings", "打开设置", "管理外观、快捷键、常用工具与文件索引", ["settings"]),
        new("diag", "复制诊断报告", "查看索引状态、连接延迟和运行摘要", ["diag"]),
        new("reindex", "重建文件索引", "重新扫描本机分区并刷新索引", ["reindex"]),
        new("quit", "退出应用", "关闭后台索引连接并释放快捷键", ["quit"])
    ];

    public PluginMetadata Metadata { get; } = new("snapfind.system", "系统命令", new Version(1, 0, 0), [">"], Priority: 80);

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public bool IsEnabled(string id)
    {
        AppSettings? settings = settingsProvider?.Invoke();
        return settings?.EnableCommonTools != false &&
               (settings?.DisabledCommonTools ?? disabledTools?.Invoke())?.Contains(id, StringComparer.OrdinalIgnoreCase) != true;
    }

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string raw = query.RawText.Trim();
        bool commandMode = raw.StartsWith('>');
        string term = commandMode ? raw[1..].TrimStart() : raw;
        AppSettings? settings = settingsProvider?.Invoke();
        List<SearchResultItem> hits = [];
        if (commandMode)
        {
            if (settings?.EnableCommands == false) return Task.FromResult<IReadOnlyList<SearchResultItem>>(hits);
            foreach (var cmd in Commands)
            {
                if (cmd.Id.StartsWith(term, StringComparison.OrdinalIgnoreCase))
                    hits.Add(new("sys:" + cmd.Id, cmd.Name, cmd.Description, 1800, "system"));
                else if (FuzzyMatch.IsMatch(cmd.Id, term) ||
                         (cmd.Id != "settings" && FuzzyMatch.IsMatch(cmd.Name, term)))
                    hits.Add(new("sys:" + cmd.Id, cmd.Name, cmd.Description, 350, "system"));
            }
        }

        if (settings?.EnableCommonTools == false || (!commandMode && term.Length == 0))
            return Task.FromResult<IReadOnlyList<SearchResultItem>>(hits);
        foreach (var tool in registry?.Invoke()?.Tools ?? CommonToolRegistry.BuiltIns)
        {
            // The settings command already appears under its original name in the full command list.
            if (tool.Id == "opt" && hits.Any(static item => item.ItemKey == "sys:settings")) continue;
            int score = term.Length == 0 ? 1500 : CommonToolMatch.Score(tool, term);
            if (score == 0) continue;

            if (!IsEnabled(tool.Id))
            {
                // An exact disabled alias must never fall through to its elevated counterpart.
                if (CommonToolMatch.IsExact(score)) return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
                continue;
            }

            string key = tool.Id == "opt" ? "sys:settings" : "sys:tool:" + tool.Id;
            string subtitle = tool.PluginName is null ? tool.Description : $"插件 · {tool.PluginName} · {tool.Description}";
            hits.Add(new(key, tool.Name, subtitle, score, "system"));
        }
        hits.Sort(static (a, b) => b.BaseScore.CompareTo(a.BaseScore));
        return Task.FromResult<IReadOnlyList<SearchResultItem>>(hits);
    }

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ContextAction>>([new("exec", "执行命令", "回车")]);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.ItemKey.StartsWith("sys:tool:plugin:", StringComparison.Ordinal)) return Task.CompletedTask;
        string id = item.ItemKey["sys:tool:".Length..];
        if (!IsEnabled(id) || registry?.Invoke() is not { } loaded)
            throw new InvalidOperationException("常用工具已停用。");
        return loaded.ExecutePluginToolAsync(id, cancellationToken);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
