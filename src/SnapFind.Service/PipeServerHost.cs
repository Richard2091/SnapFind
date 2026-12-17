using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using SnapFind.Engine;
using SnapFind.Protocol;

namespace SnapFind.Service;

/// <summary>Test/hosting seams for <see cref="PipeServerHost"/>. Defaults are the production behaviour.</summary>
public sealed class PipeServerHostOptions
{
    /// <summary>Hide other users' <c>C:\Users\&lt;OtherUser&gt;</c> trees from search results (default on).</summary>
    public bool FilterOtherUserProfiles { get; init; } = true;

    /// <summary>Pre-handshake client check. Defaults to <see cref="PipeClientInspector.Verify"/>.</summary>
    public Func<NamedPipeServerStream, ClientAdmission>? ClientVerifier { get; init; }

    /// <summary>Per-client profile filter. Defaults to <see cref="UserProfilePathFilter.CreateForClient"/>.</summary>
    public Func<PipeClientInfo?, UserProfilePathFilter>? ProfileFilterFactory { get; init; }

    /// <summary>Clock used by the reindex cooldown.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>
/// Full-duplex multiplexed Named Pipe server supporting concurrent requests, event broadcasts, and instant CancellationToken aborts.
/// Enforces the service-mode guards from docs/architecture.md §2.1: pre-handshake client token check, at most
/// <see cref="MaxConcurrentClients"/> connections, a <see cref="ReindexCooldown"/> between reindex requests, and
/// per-client filtering of other users' profile paths.
/// </summary>
public sealed class PipeServerHost : IAsyncDisposable
{
    public const int MaxConcurrentClients = 4;
    public static readonly TimeSpan ReindexCooldown = TimeSpan.FromSeconds(5);

    private const int EngineResultCap = 500;

    private readonly string _pipeName;
    private readonly bool _standalone;
    private readonly IIndexEngine _engine;
    private readonly PipeSecurity _pipeSecurity;
    private readonly Func<NamedPipeServerStream, ClientAdmission> _clientVerifier;
    private readonly Func<PipeClientInfo?, UserProfilePathFilter> _profileFilterFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<int, ClientSession> _clients = new();
    private readonly Lock _reindexGate = new();
    private long? _lastReindexTimestamp;
    private int _nextClientId;
    private long _rejectedClientCount;

    public PipeServerHost(string pipeName, bool standalone, IIndexEngine engine, PipeServerHostOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        ArgumentNullException.ThrowIfNull(engine);

        options ??= new PipeServerHostOptions();

        _pipeName = pipeName;
        _standalone = standalone;
        _engine = engine;
        _pipeSecurity = PipeSecurityFactory.Create(standalone);
        _clientVerifier = options.ClientVerifier ?? PipeClientInspector.Verify;
        _timeProvider = options.TimeProvider;
        _profileFilterFactory = options.FilterOtherUserProfiles
            ? options.ProfileFilterFactory ?? (static client => UserProfilePathFilter.CreateForClient(client?.UserSid))
            : static _ => UserProfilePathFilter.None;
    }

    /// <summary>Connections that passed admission and are currently being served.</summary>
    public int ActiveClientCount => _clients.Count;

    /// <summary>Connections dropped before the handshake by the client check.</summary>
    public long RejectedClientCount => Interlocked.Read(ref _rejectedClientCount);

    /// <param name="firstInstance">
    /// Fail (IOException / UnauthorizedAccessException) if the pipe name already exists, so another process cannot
    /// squat on it and have this server silently join its instances. Use for the very first instance only.
    /// </param>
    public NamedPipeServerStream CreateListeningInstance(bool firstInstance = false)
    {
        PipeOptions options = PipeOptions.Asynchronous;
        if (firstInstance)
        {
            options |= PipeOptions.FirstPipeInstance;
        }

        return NamedPipeServerStreamAcl.Create(
            pipeName: _pipeName,
            direction: PipeDirection.InOut,
            maxNumberOfServerInstances: MaxConcurrentClients,
            transmissionMode: PipeTransmissionMode.Byte,
            options: options,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity: _pipeSecurity);
    }

    public async Task RunAsync(NamedPipeServerStream? preboundFirstInstance = null, CancellationToken cancellationToken = default)
    {
        List<Task> activeClients = [];
        NamedPipeServerStream? nextPipe = preboundFirstInstance;
        int consecutiveConnectFailures = 0;

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Connection cap: no listening instance exists while MaxConcurrentClients are being served,
                // so extra clients see ERROR_PIPE_BUSY until a slot frees up.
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
                catch (IOException)
                {
                    // Client connected and vanished before ConnectNamedPipe completed (ERROR_NO_DATA etc.).
                    // Never let a misbehaving local client take the whole service down; back off briefly instead.
                    await server.DisposeAsync().ConfigureAwait(false);
                    consecutiveConnectFailures++;
                    TimeSpan backoff = TimeSpan.FromMilliseconds(Math.Min(1_000, 20 * consecutiveConnectFailures));
                    try
                    {
                        await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    continue;
                }
                catch
                {
                    await server.DisposeAsync().ConfigureAwait(false);
                    throw;
                }

                consecutiveConnectFailures = 0;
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
        // Pre-handshake admission: nothing is read from or written to an unverified client.
        ClientAdmission admission;
        try
        {
            admission = _clientVerifier(pipe);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            admission = ClientAdmission.Reject(ClientRejectReason.TokenUnavailable);
        }

        if (!admission.IsAllowed)
        {
            Interlocked.Increment(ref _rejectedClientCount);
            await pipe.DisposeAsync().ConfigureAwait(false);
            return;
        }

        UserProfilePathFilter profileFilter;
        try
        {
            profileFilter = _profileFilterFactory(admission.Client);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fail closed: a client whose filter cannot be built is not served.
            Interlocked.Increment(ref _rejectedClientCount);
            await pipe.DisposeAsync().ConfigureAwait(false);
            return;
        }

        int clientId = Interlocked.Increment(ref _nextClientId);
        var session = new ClientSession(pipe, new SemaphoreSlim(1, 1), profileFilter);
        _clients[clientId] = session;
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
                    handlerTasks.Add(DispatchRequestAsync(session, envelope, inFlight, requestCts));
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

            session.WriteLock.Dispose();
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task DispatchRequestAsync(
        ClientSession session,
        IpcEnvelope requestEnvelope,
        ConcurrentDictionary<long, CancellationTokenSource> inFlight,
        CancellationTokenSource requestCts)
    {
        NamedPipeServerStream pipe = session.Pipe;
        SemaphoreSlim writeLock = session.WriteLock;
        try
        {
            IpcEnvelope response = await ExecuteMethodAsync(session, requestEnvelope, requestCts.Token).ConfigureAwait(false);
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

    private async Task<IpcEnvelope> ExecuteMethodAsync(ClientSession session, IpcEnvelope envelope, CancellationToken ct)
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

                if (req.Advanced is not null)
                {
                    // Metadata reads can take seconds. Keep the pipe reader available for cancellation.
                    await Task.Yield();
                    if (!session.ProfileFilter.IsEmpty)
                        req = req with { ExcludeParent = session.ProfileFilter.IsAtOrUnderBlockedRoot };
                }
                SearchResponse result = await SearchWithProfileFilterAsync(req, session.ProfileFilter, ct).ConfigureAwait(false);
                if (req.Advanced is not null) result = result with { AdvancedApplied = true };
                return new IpcEnvelope(
                    MessageKind.Response,
                    envelope.CorrelationId,
                    envelope.Method,
                    SnapFindJsonContext.SerializeToElement(result, SnapFindJsonContext.Default.SearchResponse));
            }

            case IpcMethods.Reindex:
            {
                if (!TryEnterReindexWindow(out TimeSpan retryAfter))
                {
                    return new IpcEnvelope(
                        MessageKind.Response,
                        envelope.CorrelationId,
                        envelope.Method,
                        Error: new IpcError(
                            IpcErrorCodes.RateLimited,
                            $"Reindex is on cooldown (minimum {ReindexCooldown.TotalSeconds:0}s interval); retry in {Math.Ceiling(retryAfter.TotalSeconds):0}s."));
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

    /// <summary>
    /// Global (all clients) reindex rate limit. Every attempt inside the window is refused, and the window
    /// starts at the last accepted request.
    /// </summary>
    private bool TryEnterReindexWindow(out TimeSpan retryAfter)
    {
        lock (_reindexGate)
        {
            long now = _timeProvider.GetTimestamp();
            if (_lastReindexTimestamp is long previous)
            {
                TimeSpan elapsed = _timeProvider.GetElapsedTime(previous, now);
                if (elapsed < ReindexCooldown)
                {
                    retryAfter = ReindexCooldown - elapsed;
                    return false;
                }
            }

            _lastReindexTimestamp = now;
            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    private async Task<SearchResponse> SearchWithProfileFilterAsync(
        SearchRequest request,
        UserProfilePathFilter filter,
        CancellationToken ct)
    {
        if (filter.IsEmpty)
        {
            return await _engine.SearchAsync(request, ct).ConfigureAwait(false);
        }

        if (filter.IsAtOrUnderBlockedRoot(request.ScopePath))
        {
            return new SearchResponse([], 0, 0);
        }

        // Over-fetch so hidden rows do not starve the visible Top-N.
        int requested = Math.Clamp(request.MaxResults, 1, EngineResultCap);
        SearchRequest fetch = request with { MaxResults = Math.Min(EngineResultCap, requested * 2) };
        SearchResponse raw = await _engine.SearchAsync(fetch, ct).ConfigureAwait(false);

        var visible = new List<SearchResultDto>(Math.Min(raw.Items.Count, requested));
        int hidden = 0;
        foreach (SearchResultDto item in raw.Items)
        {
            if (filter.Hides(item))
            {
                hidden++;
            }
            else if (visible.Count < requested)
            {
                visible.Add(item);
            }
        }

        return new SearchResponse(visible, Math.Max(0, raw.TotalMatched - hidden), raw.ElapsedMs);
    }

    public async Task BroadcastEventAsync(string method, JsonElement payload, CancellationToken cancellationToken = default)
    {
        if (_clients.IsEmpty)
        {
            return;
        }

        var eventEnvelope = new IpcEnvelope(MessageKind.Event, 0, method, payload);
        foreach (KeyValuePair<int, ClientSession> kv in _clients)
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

    private sealed record ClientSession(NamedPipeServerStream Pipe, SemaphoreSlim WriteLock, UserProfilePathFilter ProfileFilter);
}
