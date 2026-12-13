using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using SnapFind.Engine;
using SnapFind.Protocol;

namespace SnapFind.Service;

/// <summary>
/// Full-duplex multiplexed Named Pipe server supporting concurrent requests, event broadcasts, and instant CancellationToken aborts.
/// </summary>
public sealed class PipeServerHost : IAsyncDisposable
{
    public const int MaxConcurrentClients = 4;
    private static readonly TimeSpan ReindexCooldown = TimeSpan.FromSeconds(5);

    private readonly string _pipeName;
    private readonly bool _standalone;
    private readonly IIndexEngine _engine;
    private readonly PipeSecurity _pipeSecurity;
    private readonly ConcurrentDictionary<int, (NamedPipeServerStream Pipe, SemaphoreSlim WriteLock)> _clients = new();
    private int _nextClientId;
    private long _lastReindexTimestamp;

    public PipeServerHost(string pipeName, bool standalone, IIndexEngine engine)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(engine);

        _pipeName = pipeName;
        _standalone = standalone;
        _engine = engine;
        _pipeSecurity = PipeSecurityFactory.Create(standalone);
    }

    public NamedPipeServerStream CreateListeningInstance()
    {
        return NamedPipeServerStreamAcl.Create(
            pipeName: _pipeName,
            direction: PipeDirection.InOut,
            maxNumberOfServerInstances: MaxConcurrentClients,
            transmissionMode: PipeTransmissionMode.Byte,
            options: PipeOptions.Asynchronous,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity: _pipeSecurity);
    }

    public async Task RunAsync(NamedPipeServerStream? preboundFirstInstance = null, CancellationToken cancellationToken = default)
    {
        List<Task> activeClients = [];
        NamedPipeServerStream? nextPipe = preboundFirstInstance;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Prune finished client tasks.
                activeClients.RemoveAll(static t => t.IsCompleted);
                if (activeClients.Count >= MaxConcurrentClients)
                {
                    await Task.WhenAny(activeClients).ConfigureAwait(false);
                    activeClients.RemoveAll(static t => t.IsCompleted);
                }

                NamedPipeServerStream server = nextPipe ?? CreateListeningInstance();
                nextPipe = null;

                try
                {
                    await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                    break;
                }
                catch
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                activeClients.Add(HandleClientAsync(server, cancellationToken));
            }
        }
        finally
        {
            if (nextPipe is not null)
            {
                await nextPipe.DisposeAsync().ConfigureAwait(false);
            }

            if (activeClients.Count > 0)
            {
                await Task.WhenAll(activeClients).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken hostCancellation)
    {
        int clientId = Interlocked.Increment(ref _nextClientId);
        var writeLock = new SemaphoreSlim(1, 1);
        _clients[clientId] = (pipe, writeLock);
        var inFlight = new ConcurrentDictionary<long, CancellationTokenSource>();
        List<Task> handlerTasks = [];

        try
        {
            while (!hostCancellation.IsCancellationRequested && pipe.IsConnected)
            {
                IpcEnvelope? envelope;
                try
                {
                    envelope = await IpcFrameCodec.ReadEnvelopeAsync(pipe, hostCancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (IOException)
                {
                    break;
                }
                catch (InvalidDataException)
                {
                    break;
                }

                if (envelope is null)
                {
                    break;
                }

                if (envelope.Kind == MessageKind.Cancel)
                {
                    if (inFlight.TryRemove(envelope.CorrelationId, out CancellationTokenSource? cts))
                    {
                        await cts.CancelAsync().ConfigureAwait(false);
                    }

                    continue;
                }

                if (envelope.Kind == MessageKind.Request)
                {
                    var requestCts = CancellationTokenSource.CreateLinkedTokenSource(hostCancellation);
                    inFlight[envelope.CorrelationId] = requestCts;

                    handlerTasks.RemoveAll(static t => t.IsCompleted);
                    handlerTasks.Add(DispatchRequestAsync(pipe, writeLock, envelope, inFlight, requestCts));
                }
            }
        }
        finally
        {
            _clients.TryRemove(clientId, out _);

            foreach (KeyValuePair<long, CancellationTokenSource> entry in inFlight)
            {
                try
                {
                    await entry.Value.CancelAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Best-effort cancellation on disconnect.
                }
            }

            if (handlerTasks.Count > 0)
            {
                try
                {
                    await Task.WhenAll(handlerTasks).ConfigureAwait(false);
                }
                catch
                {
                    // Handlers catch their own exceptions; ignore any teardown noise.
                }
            }

            writeLock.Dispose();
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task DispatchRequestAsync(
        NamedPipeServerStream pipe,
        SemaphoreSlim writeLock,
        IpcEnvelope requestEnvelope,
        ConcurrentDictionary<long, CancellationTokenSource> inFlight,
        CancellationTokenSource requestCts)
    {
        try
        {
            IpcEnvelope response = await ExecuteMethodAsync(requestEnvelope, requestCts.Token).ConfigureAwait(false);
            if (!requestCts.IsCancellationRequested && pipe.IsConnected)
            {
                await IpcFrameCodec.WriteEnvelopeAsync(pipe, response, writeLock, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            if (pipe.IsConnected)
            {
                var canceledResp = new IpcEnvelope(
                    MessageKind.Response,
                    requestEnvelope.CorrelationId,
                    requestEnvelope.Method,
                    Error: new IpcError(IpcErrorCodes.Canceled, "Request canceled."));
                try
                {
                    await IpcFrameCodec.WriteEnvelopeAsync(pipe, canceledResp, writeLock, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore write errors on closing pipe.
                }
            }
        }
        catch (Exception ex)
        {
            if (pipe.IsConnected)
            {
                var errorResp = new IpcEnvelope(
                    MessageKind.Response,
                    requestEnvelope.CorrelationId,
                    requestEnvelope.Method,
                    Error: new IpcError(IpcErrorCodes.InternalError, ex.Message));
                try
                {
                    await IpcFrameCodec.WriteEnvelopeAsync(pipe, errorResp, writeLock, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore write errors on closing pipe.
                }
            }
        }
        finally
        {
            inFlight.TryRemove(requestEnvelope.CorrelationId, out _);
            requestCts.Dispose();
        }
    }

    private async Task<IpcEnvelope> ExecuteMethodAsync(IpcEnvelope envelope, CancellationToken ct)
    {
        switch (envelope.Method)
        {
            case IpcMethods.Status:
            {
                string mode = _standalone ? "Standalone" : "Service";
                StatusResponse status = _engine.GetStatus(mode);
                return new IpcEnvelope(
                    MessageKind.Response,
                    envelope.CorrelationId,
                    envelope.Method,
                    SnapFindJsonContext.SerializeToElement(status, SnapFindJsonContext.Default.StatusResponse));
            }

            case IpcMethods.Search:
            {
                SearchRequest? req = SnapFindJsonContext.DeserializePayload(envelope.Payload, SnapFindJsonContext.Default.SearchRequest);
                if (req is null)
                {
                    return new IpcEnvelope(
                        MessageKind.Response,
                        envelope.CorrelationId,
                        envelope.Method,
                        Error: new IpcError(IpcErrorCodes.InvalidPayload, "Missing or invalid search payload."));
                }

                SearchResponse result = await _engine.SearchAsync(req, ct).ConfigureAwait(false);
                return new IpcEnvelope(
                    MessageKind.Response,
                    envelope.CorrelationId,
                    envelope.Method,
                    SnapFindJsonContext.SerializeToElement(result, SnapFindJsonContext.Default.SearchResponse));
            }

            case IpcMethods.Reindex:
            {
                long now = Stopwatch.GetTimestamp();
                long prev = Interlocked.Read(ref _lastReindexTimestamp);
                if (prev != 0 && Stopwatch.GetElapsedTime(prev, now) < ReindexCooldown)
                {
                    return new IpcEnvelope(
                        MessageKind.Response,
                        envelope.CorrelationId,
                        envelope.Method,
                        Error: new IpcError(IpcErrorCodes.RateLimited, "Reindex is on cooldown (minimum 5s interval)."));
                }

                if (Interlocked.CompareExchange(ref _lastReindexTimestamp, now, prev) != prev)
                {
                    return new IpcEnvelope(
                        MessageKind.Response,
                        envelope.CorrelationId,
                        envelope.Method,
                        Error: new IpcError(IpcErrorCodes.RateLimited, "Reindex already triggered."));
                }

                ReindexRequest? req = SnapFindJsonContext.DeserializePayload(envelope.Payload, SnapFindJsonContext.Default.ReindexRequest);
                ReindexResponse resp = await _engine.TriggerReindexAsync(req?.DriveLetter, ct).ConfigureAwait(false);
                return new IpcEnvelope(
                    MessageKind.Response,
                    envelope.CorrelationId,
                    envelope.Method,
                    SnapFindJsonContext.SerializeToElement(resp, SnapFindJsonContext.Default.ReindexResponse));
            }

            default:
                return new IpcEnvelope(
                    MessageKind.Response,
                    envelope.CorrelationId,
                    envelope.Method,
                    Error: new IpcError(IpcErrorCodes.UnknownMethod, $"Unknown method '{envelope.Method}'."));
        }
    }

    public async Task BroadcastEventAsync(string method, JsonElement payload, CancellationToken cancellationToken = default)
    {
        if (_clients.IsEmpty)
        {
            return;
        }

        var eventEnvelope = new IpcEnvelope(MessageKind.Event, 0, method, payload);
        foreach (KeyValuePair<int, (NamedPipeServerStream Pipe, SemaphoreSlim WriteLock)> kv in _clients)
        {
            if (!kv.Value.Pipe.IsConnected)
            {
                continue;
            }

            try
            {
                await IpcFrameCodec.WriteEnvelopeAsync(kv.Value.Pipe, eventEnvelope, kv.Value.WriteLock, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore disconnected client write errors.
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
