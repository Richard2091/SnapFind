using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using SnapFind.Protocol;

namespace SnapFind.Core.Ipc;

public enum IpcConnectionState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2
}

public sealed class IpcRemoteException : Exception
{
    public string Code { get; }

    public IpcRemoteException(IpcError error)
        : base($"{error.Code}: {error.Message}")
    {
        Code = error.Code;
    }
}

/// <summary>
/// Full-duplex Named Pipe client with exponential-backoff reconnection and cooperative request cancellation.
/// </summary>
public sealed class SnapFindIpcClient : IAsyncDisposable
{
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(500),
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(5)
    ];

    private readonly string[] _pipeCandidates;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<IpcEnvelope>> _pending = new();

    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _sessionCts;
    private Task? _readLoopTask;
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectTask;
    private long _nextCorrelationId;
    private int _state;
    private bool _disposed;

    private string? _activePipeName;

    /// <param name="pipeName">Preferred pipe (tried first on every connect attempt).</param>
    /// <param name="fallbackPipeNames">
    /// Pipes tried in order when the preferred one is unreachable, e.g. the shared elevated-task pipe when the
    /// app fell back to a per-process pipe at startup but the shared service came up later.
    /// </param>
    public SnapFindIpcClient(string pipeName = "SnapFind.Ipc.v1", IReadOnlyList<string>? fallbackPipeNames = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        List<string> candidates = [pipeName];
        foreach (string name in fallbackPipeNames ?? [])
        {
            if (!string.IsNullOrWhiteSpace(name) && !candidates.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                candidates.Add(name);
            }
        }

        _pipeCandidates = [.. candidates];
    }

    /// <summary>Pipe name of the current (or most recent) successful connection; null if never connected.</summary>
    public string? ActivePipeName => Volatile.Read(ref _activePipeName);

    public IpcConnectionState ConnectionState => (IpcConnectionState)Volatile.Read(ref _state);

    public event Action<IpcConnectionState>? ConnectionStateChanged;
    public event Action<IndexProgressEvent>? IndexProgressReceived;
    public event Action<IndexReadyEvent>? IndexReadyReceived;

    public async Task ConnectAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_pipe is { IsConnected: true })
            {
                return;
            }

            SetState(IpcConnectionState.Connecting);
            await CloseCurrentPipeAsync().ConfigureAwait(false);

            int timeoutMs = timeout.HasValue ? (int)Math.Clamp(timeout.Value.TotalMilliseconds, 50, 30_000) : 2_000;
            NamedPipeClientStream? pipe = null;
            ExceptionDispatchInfo? lastError = null;

            foreach (string candidate in _pipeCandidates)
            {
                var attempt = new NamedPipeClientStream(
                    serverName: ".",
                    pipeName: candidate,
                    direction: PipeDirection.InOut,
                    options: PipeOptions.Asynchronous);

                try
                {
                    await attempt.ConnectAsync(timeoutMs, cancellationToken).ConfigureAwait(false);
                    pipe = attempt;
                    Volatile.Write(ref _activePipeName, candidate);
                    break;
                }
                catch (Exception ex)
                {
                    await attempt.DisposeAsync().ConfigureAwait(false);
                    lastError = ExceptionDispatchInfo.Capture(ex);
                    if (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                }
            }

            if (pipe is null)
            {
                SetState(IpcConnectionState.Disconnected);
                lastError!.Throw();
            }

            _pipe = pipe;
            _sessionCts = new CancellationTokenSource();
            // Mark Connected before the read loop starts: if the server drops us immediately (e.g. the service
            // rejects a Low IL / AppContainer caller before the handshake), the loop's Disconnected must win.
            SetState(IpcConnectionState.Connected);
            _readLoopTask = RunReadLoopAsync(pipe, _sessionCts.Token);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public void StartAutoReconnect()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_reconnectTask is not null)
        {
            return;
        }

        _reconnectCts = new CancellationTokenSource();
        CancellationToken ct = _reconnectCts.Token;

        _reconnectTask = Task.Run(async () =>
        {
            int attempt = 0;
            while (!ct.IsCancellationRequested)
            {
                if (ConnectionState != IpcConnectionState.Connected)
                {
                    try
                    {
                        await ConnectAsync(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
                        attempt = 0;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        TimeSpan delay = BackoffSchedule[Math.Min(attempt, BackoffSchedule.Length - 1)];
                        attempt++;
                        try
                        {
                            await Task.Delay(delay, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                        continue;
                    }
                }

                try
                {
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, ct);
    }

    public Task<StatusResponse> GetStatusAsync(CancellationToken cancellationToken = default)
        => SendRequestAsync(
            IpcMethods.Status,
            payload: null,
            responseTypeInfo: SnapFindJsonContext.Default.StatusResponse,
            cancellationToken: cancellationToken);

    public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        JsonElement payload = SnapFindJsonContext.SerializeToElement(request, SnapFindJsonContext.Default.SearchRequest);
        return SendRequestAsync(
            IpcMethods.Search,
            payload,
            SnapFindJsonContext.Default.SearchResponse,
            cancellationToken);
    }

    public Task<ReindexResponse> ReindexAsync(ReindexRequest? request = null, CancellationToken cancellationToken = default)
    {
        JsonElement payload = SnapFindJsonContext.SerializeToElement(
            request ?? new ReindexRequest(),
            SnapFindJsonContext.Default.ReindexRequest);
        return SendRequestAsync(
            IpcMethods.Reindex,
            payload,
            SnapFindJsonContext.Default.ReindexResponse,
            cancellationToken);
    }

    private async Task<TResponse> SendRequestAsync<TResponse>(
        string method,
        JsonElement? payload,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        NamedPipeClientStream? pipe = _pipe;
        if (pipe is null || !pipe.IsConnected)
        {
            throw new IOException("Named Pipe client is not connected.");
        }

        long id = Interlocked.Increment(ref _nextCorrelationId);
        var tcs = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        using CancellationTokenRegistration cancelReg = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(id, out TaskCompletionSource<IpcEnvelope>? pendingTcs))
            {
                pendingTcs.TrySetCanceled(cancellationToken);
                _ = SendCancelFrameBestEffortAsync(pipe, id, method);
            }
        });

        try
        {
            var requestEnvelope = new IpcEnvelope(MessageKind.Request, id, method, payload);
            await IpcFrameCodec.WriteEnvelopeAsync(pipe, requestEnvelope, _writeLock, cancellationToken).ConfigureAwait(false);

            IpcEnvelope response = await tcs.Task.ConfigureAwait(false);
            if (response.Error is not null)
            {
                if (string.Equals(response.Error.Code, IpcErrorCodes.Canceled, StringComparison.Ordinal))
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                throw new IpcRemoteException(response.Error);
            }

            return SnapFindJsonContext.DeserializePayload(response.Payload, responseTypeInfo)
                ?? throw new InvalidDataException($"Empty response payload for method '{method}'.");
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }
    }

    private async Task SendCancelFrameBestEffortAsync(NamedPipeClientStream pipe, long correlationId, string method)
    {
        try
        {
            if (pipe.IsConnected)
            {
                var cancelEnvelope = new IpcEnvelope(MessageKind.Cancel, correlationId, method);
                await IpcFrameCodec.WriteEnvelopeAsync(pipe, cancelEnvelope, _writeLock, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            // Best-effort cancel notification.
        }
    }

    private async Task RunReadLoopAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                IpcEnvelope? envelope = await IpcFrameCodec.ReadEnvelopeAsync(pipe, ct).ConfigureAwait(false);
                if (envelope is null)
                {
                    break;
                }

                if (envelope.Kind == MessageKind.Response)
                {
                    if (_pending.TryRemove(envelope.CorrelationId, out TaskCompletionSource<IpcEnvelope>? tcs))
                    {
                        tcs.TrySetResult(envelope);
                    }
                }
                else if (envelope.Kind == MessageKind.Event)
                {
                    DispatchEvent(envelope);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            FailAllPending(ex);
        }
        finally
        {
            FailAllPending(new IOException("Named Pipe connection closed."));
            if (!_disposed)
            {
                SetState(IpcConnectionState.Disconnected);
            }
        }
    }

    private void DispatchEvent(IpcEnvelope envelope)
    {
        if (string.Equals(envelope.Method, IpcMethods.IndexProgress, StringComparison.Ordinal))
        {
            IndexProgressEvent? evt = SnapFindJsonContext.DeserializePayload(
                envelope.Payload,
                SnapFindJsonContext.Default.IndexProgressEvent);
            if (evt is not null)
            {
                IndexProgressReceived?.Invoke(evt);
            }
        }
        else if (string.Equals(envelope.Method, IpcMethods.IndexReady, StringComparison.Ordinal))
        {
            IndexReadyEvent? evt = SnapFindJsonContext.DeserializePayload(
                envelope.Payload,
                SnapFindJsonContext.Default.IndexReadyEvent);
            if (evt is not null)
            {
                IndexReadyReceived?.Invoke(evt);
            }
        }
    }

    private void FailAllPending(Exception ex)
    {
        foreach (KeyValuePair<long, TaskCompletionSource<IpcEnvelope>> item in _pending)
        {
            if (_pending.TryRemove(item.Key, out TaskCompletionSource<IpcEnvelope>? tcs))
            {
                tcs.TrySetException(ex);
            }
        }
    }

    private void SetState(IpcConnectionState state)
    {
        int prev = Interlocked.Exchange(ref _state, (int)state);
        if (prev != (int)state)
        {
            ConnectionStateChanged?.Invoke(state);
        }
    }

    private async Task CloseCurrentPipeAsync()
    {
        if (_sessionCts is not null)
        {
            await _sessionCts.CancelAsync().ConfigureAwait(false);
            _sessionCts.Dispose();
            _sessionCts = null;
        }

        if (_pipe is not null)
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
            _pipe = null;
        }

        if (_readLoopTask is not null)
        {
            try
            {
                await _readLoopTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore teardown exceptions.
            }

            _readLoopTask = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        if (_reconnectCts is not null)
        {
            await _reconnectCts.CancelAsync().ConfigureAwait(false);
            _reconnectCts.Dispose();
        }

        if (_reconnectTask is not null)
        {
            try
            {
                await _reconnectTask.ConfigureAwait(false);
            }
            catch
            {
                // Ignore.
            }
        }

        await CloseCurrentPipeAsync().ConfigureAwait(false);
        _connectLock.Dispose();
        _writeLock.Dispose();
    }
}
