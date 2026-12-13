using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace SnapFind.Platform.Win32.Threading;

/// <summary>
/// Dedicated single-thread STA worker enforcing a 400 ms hard timeout across all Win32/COM/UIA calls
/// and recording the last 20 degradation/timeout/UIPI entries for >diag.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Intentional worker queue naming.")]
public sealed class StaWorkerQueue : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(400);
    private const int MaxLogEntries = 20;

    private readonly BlockingCollection<Action> _queue = new(boundedCapacity: 256);
    private readonly Thread _thread;
    private readonly Lock _logLock = new();
    private readonly Queue<string> _degradationLogs = new(MaxLogEntries);
    private bool _disposed;

    public StaWorkerQueue()
    {
        _thread = new Thread(RunStaLoop)
        {
            Name = "SnapFind.Win32.STA",
            IsBackground = true
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public int ManagedThreadId => _thread.ManagedThreadId;

    public void RecordDegradation(string category, string detail)
    {
        string entry = string.Create(
            CultureInfo.InvariantCulture,
            $"[{DateTime.Now:HH:mm:ss.fff}] [{category}] {detail}");

        lock (_logLock)
        {
            if (_degradationLogs.Count >= MaxLogEntries)
            {
                _degradationLogs.Dequeue();
            }

            _degradationLogs.Enqueue(entry);
        }
    }

    public IReadOnlyList<string> GetRecentDegradationLogs()
    {
        lock (_logLock)
        {
            return [.. _degradationLogs];
        }
    }

    public async Task<T> InvokeAsync<T>(
        Func<T> work,
        TimeSpan? timeout = null,
        string? operationName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        TimeSpan effectiveTimeout = timeout ?? DefaultTimeout;
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        bool accepted = _queue.TryAdd(() =>
        {
            if (tcs.Task.IsCompleted) return;
            try
            {
                T result = work();
                tcs.TrySetResult(result);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!accepted)
        {
            RecordDegradation("STA_QUEUE_FULL", operationName ?? "Unnamed");
            throw new TimeoutException($"STA worker queue saturated during '{operationName ?? "work"}'.");
        }

        try
        {
            return await tcs.Task.WaitAsync(effectiveTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            tcs.TrySetCanceled(CancellationToken.None);
            RecordDegradation("STA_TIMEOUT", $"{operationName ?? "Work"} exceeded {effectiveTimeout.TotalMilliseconds:0}ms");
            throw;
        }
    }

    public Task InvokeAsync(
        Action work,
        TimeSpan? timeout = null,
        string? operationName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return InvokeAsync(() =>
        {
            work();
            return true;
        }, timeout, operationName, cancellationToken);
    }

    private void RunStaLoop()
    {
        foreach (Action item in _queue.GetConsumingEnumerable())
        {
            try
            {
                item();
            }
            catch
            {
                // Individual work items capture exceptions via TaskCompletionSource.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromMilliseconds(300));
        _queue.Dispose();
    }
}
