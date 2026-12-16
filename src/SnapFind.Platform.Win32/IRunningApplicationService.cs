namespace SnapFind.Platform.Win32;

public sealed record RunningApplicationInstance(
    int ProcessId, long StartTimeUtcTicks, string ExecutablePath, string WindowTitle, bool IsUnresponsive = false);

public enum EndApplicationResult
{
    Ended,
    AlreadyExited,
    AccessDenied,
    Protected,
    Failed
}

public interface IRunningApplicationService
{
    Task<IReadOnlyDictionary<string, IReadOnlyList<RunningApplicationInstance>>> FindAsync(
        IReadOnlyCollection<string> appPaths, CancellationToken ct = default);

    Task<EndApplicationResult> EndAsync(RunningApplicationInstance instance, CancellationToken ct = default);
}
