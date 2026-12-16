// SPDX-License-Identifier: MIT
namespace SnapFind.PluginSdk;

public sealed record PluginMetadata(
    string Id,
    string Name,
    Version Version,
    IReadOnlyList<string> TriggerKeywords,
    int Priority = 0);

public sealed record SearchQuery(
    string RawText,
    string QueryText,
    string? TriggerKeyword = null,
    string? ScopePath = null,
    int MaxResults = 50);

public sealed record SearchResultItem(
    string ItemKey,
    string Title,
    string Subtitle,
    double BaseScore,
    string? IconKey = null);

public sealed record ContextAction(
    string Id,
    string Label,
    string? Shortcut = null);

public interface IPluginContext
{
    string AppDataDirectory { get; }
    void LogInfo(string message);
    void LogError(string message, Exception? exception = null);
}

public interface ISnapFindPlugin : IAsyncDisposable
{
    PluginMetadata Metadata { get; }

    Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default);

    Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default);
}
