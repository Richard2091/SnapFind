using System.Text.Json;

namespace SnapFind.Protocol;

public enum MessageKind : byte
{
    Request = 1,
    Response = 2,
    Cancel = 3,
    Event = 4
}

public enum SearchFilter : byte
{
    All = 0,
    File = 1,
    Folder = 2
}

public enum VolumeState : byte
{
    Idle = 0,
    Scanning = 1,
    Watching = 2,
    Error = 3
}

public static class IpcMethods
{
    public const string Search = "search";
    public const string Status = "status";
    public const string Reindex = "reindex";
    public const string IndexProgress = "index.progress";
    public const string IndexReady = "index.ready";
}

public static class IpcErrorCodes
{
    public const string UnknownMethod = "UNKNOWN_METHOD";
    public const string InvalidPayload = "INVALID_PAYLOAD";
    public const string RateLimited = "RATE_LIMITED";
    public const string Canceled = "CANCELED";
    public const string InternalError = "INTERNAL_ERROR";
}

public sealed record IpcError(string Code, string Message);

public sealed record IpcEnvelope(
    MessageKind Kind,
    long CorrelationId,
    string Method,
    JsonElement? Payload = null,
    IpcError? Error = null);

public sealed record SearchRequest(
    string Query,
    string? ScopePath = null,
    int MaxResults = 150,
    SearchFilter Filter = SearchFilter.All);

/// <summary>
/// Stage-1 file/directory hit from SnapFind.Service (size and modifiedUtcTicks are lazily enriched on UI Top-50).
/// </summary>
public sealed record SearchResultDto(
    string Name,
    string ParentPath,
    bool IsDir,
    int BaseScore,
    int[][] MatchRanges,
    bool IsHiddenOrSystem = false);

public sealed record SearchResponse(
    IReadOnlyList<SearchResultDto> Items,
    int TotalMatched,
    double ElapsedMs);

public sealed record VolumeStatusDto(
    string DriveLetter,
    VolumeState State,
    int EntryCount,
    bool SnapshotHit,
    double? StartupMs,
    string? ErrorMessage = null);

public sealed record StatusResponse(
    IReadOnlyList<VolumeStatusDto> Volumes,
    long TotalEntries,
    long WorkingSetBytes,
    string? ServiceMode = null);

public sealed record ReindexRequest(string? DriveLetter = null);

public sealed record ReindexResponse(bool Accepted, string Message);

public sealed record IndexProgressEvent(string DriveLetter, int ScannedCount, int Percent);

public sealed record IndexReadyEvent(int TotalVolumes, long TotalEntries, double ElapsedMs);
