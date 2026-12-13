using SnapFind.PluginSdk;

namespace SnapFind.Plugins.Apps;

public sealed class AppsPlugin : ISnapFindPlugin
{
    public PluginMetadata Metadata { get; } = new("snapfind.apps", "Applications", new Version(1, 0, 0), [], Priority: 90);

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<SearchResultItem>>([]);

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ContextAction>>([]);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
