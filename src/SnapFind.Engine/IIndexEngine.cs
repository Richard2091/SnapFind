using SnapFind.Protocol;

namespace SnapFind.Engine;

public interface IIndexEngine
{
    Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default);

    StatusResponse GetStatus(string? serviceMode = null);

    Task<ReindexResponse> TriggerReindexAsync(string? driveLetter, CancellationToken cancellationToken = default);
}
