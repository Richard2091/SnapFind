using SnapFind.PluginSdk;

namespace SnapFind.Plugins.SystemCommands;

public sealed class SystemCommandsPlugin : ISnapFindPlugin
{
    private readonly record struct CommandEntry(string Command, string Title, string Subtitle, string ItemKey);

    private static readonly CommandEntry[] Commands =
    [
        new(">settings", ">settings · 打开 SnapFind 偏好设置", "切换双色主题、热键、Listary 收藏目录与服务管理", "sys:settings"),
        new(">diag", ">diag · 生成并复制系统自诊断报告", "查看 NTFS 卷状态、IPC 延迟、服务模式与运行摘要", "sys:diag"),
        new(">reindex", ">reindex · 重建本地 NTFS 文件索引", "触发后台服务重新扫描全部分区并刷新快照", "sys:reindex"),
        new(">quit", ">quit · 退出 SnapFind", "安全关闭后台索引连接并释放热键", "sys:quit")
    ];

    public PluginMetadata Metadata { get; } = new("snapfind.system", "System & Diagnostics", new Version(1, 0, 0), [">"], Priority: 80);

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        string raw = query.RawText.Trim();
        if (!raw.StartsWith('>'))
        {
            return Task.FromResult<IReadOnlyList<SearchResultItem>>([]);
        }

        List<SearchResultItem> hits = [];
        foreach (CommandEntry cmd in Commands)
        {
            if (raw == ">" || cmd.Command.Contains(raw, StringComparison.OrdinalIgnoreCase))
            {
                double score = cmd.Command.StartsWith(raw, StringComparison.OrdinalIgnoreCase) ? 1800 : 1200;
                hits.Add(new SearchResultItem(cmd.ItemKey, cmd.Title, cmd.Subtitle, score, "system"));
            }
        }

        return Task.FromResult<IReadOnlyList<SearchResultItem>>(hits);
    }

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ContextAction>>([new("exec", "执行命令", "Enter")]);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
