using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using SnapFind.PluginSdk;

namespace SnapFind.Core.Plugins;

/// <summary>
/// P0 <c>oneshot</c> script plugin: only answers when the query starts with its word trigger, debounces 100 ms,
/// then spawns the interpreter once per request (stdin = one JSON line, stdout = JSON result) under a
/// 1500 ms hard kill.
/// </summary>
public sealed class ScriptPluginHost : ISnapFindPlugin, IPluginQueryTimeoutPolicy, IPluginActionProbe
{
    public const int DebounceMs = 100;
    public const int MaxItems = 50;
    private const double DefaultScore = 500;
    private const double MaxAbsScore = 10_000;

    private static readonly JsonSerializerOptions RequestOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions ResponseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly PluginManifest _manifest;
    private readonly IPluginHostServices _services;
    private readonly string _trigger;
    private Dictionary<string, ScriptExec> _execByKey = new(StringComparer.Ordinal);
    private long _requestId;
    private IPluginContext? _context;

    private sealed record ScriptExec(string Kind, string Target);

    public ScriptPluginHost(PluginManifest manifest, IPluginHostServices services, string? triggerOverride = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(services);
        if (manifest.Kind != PluginKind.Script)
        {
            throw new ArgumentException("Manifest is not a script plugin.", nameof(manifest));
        }

        _manifest = manifest;
        _services = services;
        _trigger = triggerOverride ?? manifest.Trigger!;
        Metadata = new PluginMetadata(manifest.Id, manifest.Name, manifest.Version, [_trigger], manifest.Priority);
    }

    public PluginMetadata Metadata { get; }

    public string Trigger => _trigger;

    /// <summary>Debounce + script budget + process start/teardown slack.</summary>
    public TimeSpan QueryTimeout => TimeSpan.FromMilliseconds(DebounceMs + _manifest.TimeoutMs + 400);

    public string? LastError { get; private set; }

    public Task InitializeAsync(IPluginContext context, CancellationToken cancellationToken = default)
    {
        _context = context;
        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<SearchResultItem>> QueryAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!PluginTriggerMatcher.TryMatch(Metadata.TriggerKeywords, query.RawText, out string trigger, out string remainder))
        {
            return [];
        }

        // Debounce: the orchestrator cancels this token on every newer keystroke.
        await Task.Delay(DebounceMs, cancellationToken).ConfigureAwait(false);

        long id = Interlocked.Increment(ref _requestId);
        string request = JsonSerializer.Serialize(
            new ScriptRequest(id, "query", trigger, remainder, query.ScopePath),
            RequestOptions);

        var psi = ScriptProcessRunner.CreateStartInfo(
            _manifest.Command!,
            _manifest.Args,
            _manifest.Directory,
            new Dictionary<string, string>
            {
                ["SNAPFIND_PLUGIN_ID"] = _manifest.Id,
                ["SNAPFIND_PLUGIN_DIR"] = _manifest.Directory
            });

        ScriptRunResult run;
        try
        {
            run = await ScriptProcessRunner.RunAsync(psi, request, TimeSpan.FromMilliseconds(_manifest.TimeoutMs), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
            throw;
        }

        if (run.ExitCode != 0 && string.IsNullOrWhiteSpace(run.StandardOutput))
        {
            string detail = LastLine(run.StandardErrorTail);
            Fail($"脚本退出码 {run.ExitCode}{(detail.Length > 0 ? "：" + detail : string.Empty)}");
            throw new InvalidOperationException(LastError);
        }

        (IReadOnlyList<SearchResultItem> items, Dictionary<string, ScriptExec> execMap) = ParseResponse(run.StandardOutput, id);
        Volatile.Write(ref _execByKey, execMap);
        LastError = null;
        return items;
    }

    public Task<IReadOnlyList<ContextAction>> GetActionsAsync(SearchResultItem item, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ContextAction>>([new("open", "执行", "Enter")]);

    // Use an isolated response map so simultaneous ordinary searches cannot replace this action.
    internal async Task ExecuteToolAsync(string key, CancellationToken ct)
    {
        await using var request = new ScriptPluginHost(_manifest, _services, _trigger);
        string id = key[(key.LastIndexOf(':') + 1)..];
        var items = await request.QueryAsync(new($"{_trigger} {id}", id, _trigger), ct).ConfigureAwait(false);
        var item = items.SingleOrDefault(candidate => candidate.ItemKey == key && request.CanExecute(candidate))
            ?? throw new InvalidOperationException("插件未返回该工具的可执行动作。");
        await request.ExecuteAsync(item, null, ct).ConfigureAwait(false);
    }

    /// <summary>Results without an <c>exec</c> block are hints: confirming them does nothing.</summary>
    public bool CanExecute(SearchResultItem item)
        => item is not null && Volatile.Read(ref _execByKey).ContainsKey(item.ItemKey);

    public Task ExecuteAsync(SearchResultItem item, ContextAction? action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!Volatile.Read(ref _execByKey).TryGetValue(item.ItemKey, out ScriptExec? exec))
        {
            throw new InvalidOperationException("该结果没有可执行的动作");
        }

        switch (exec.Kind)
        {
            case "openUrl":
                if (!TryParseWebUrl(exec.Target, out Uri? uri))
                {
                    throw new InvalidOperationException("已拦截：openUrl 仅允许 http:// 与 https:// 链接");
                }

                _services.OpenUrl(uri);
                break;

            case "copyText":
                _services.CopyText(exec.Target);
                break;

            default:
                throw new NotSupportedException($"不支持的动作类型 \"{exec.Kind}\"（可选 openUrl / copyText）");
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static bool TryParseWebUrl(string? target, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(target)
            || !Uri.TryCreate(target.Trim(), UriKind.Absolute, out Uri? parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    private (IReadOnlyList<SearchResultItem>, Dictionary<string, ScriptExec>) ParseResponse(string stdout, long requestId)
    {
        JsonDocument doc = ParseJsonLenient(stdout)
            ?? throw new InvalidDataException(Fail("脚本 stdout 不是合法 JSON"));

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(Fail("脚本返回的 JSON 根节点必须是对象"));
            }

            if (root.TryGetProperty("id", out JsonElement idEl) && idEl.TryGetInt64(out long respId) && respId != requestId)
            {
                return ([], new Dictionary<string, ScriptExec>(StringComparer.Ordinal));
            }

            var items = new List<SearchResultItem>();
            var execMap = new Dictionary<string, ScriptExec>(StringComparer.Ordinal);
            if (!root.TryGetProperty("items", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            {
                return (items, execMap);
            }

            int index = 0;
            foreach (JsonElement el in arr.EnumerateArray())
            {
                if (items.Count >= MaxItems) break;
                index++;
                if (el.ValueKind != JsonValueKind.Object) continue;

                string? title = ReadString(el, "title");
                if (string.IsNullOrWhiteSpace(title)) continue;

                string localId = ReadString(el, "id") ?? index.ToString(CultureInfo.InvariantCulture);
                string key = $"plugin:{_manifest.Id}:{localId}";
                double score = el.TryGetProperty("score", out JsonElement s) && s.TryGetDouble(out double sv) && double.IsFinite(sv)
                    ? Math.Clamp(sv, -MaxAbsScore, MaxAbsScore)
                    : DefaultScore;

                items.Add(new SearchResultItem(key, title, ReadString(el, "subtitle") ?? string.Empty, score, "script"));

                if (el.TryGetProperty("exec", out JsonElement exec) && exec.ValueKind == JsonValueKind.Object)
                {
                    string? kind = ReadString(exec, "kind");
                    string? target = ReadString(exec, "target");
                    if (kind is not null && target is not null)
                    {
                        execMap[key] = new ScriptExec(kind, target);
                    }
                }
            }

            return (items, execMap);
        }
    }

    /// <summary>Accepts a single (possibly pretty-printed) JSON document, or debug lines followed by a final JSON line.</summary>
    private static JsonDocument? ParseJsonLenient(string stdout)
    {
        string trimmed = stdout.Trim();
        if (trimmed.Length == 0) return null;

        try
        {
            return JsonDocument.Parse(trimmed, ResponseOptions);
        }
        catch (JsonException)
        {
            string last = LastLine(trimmed);
            if (last.Length == 0 || last == trimmed) return null;
            try
            {
                return JsonDocument.Parse(last, ResponseOptions);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    private static string? ReadString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null
        };
    }

    private static string LastLine(string text)
    {
        string[] lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Length == 0 ? string.Empty : lines[^1];
    }

    private string Fail(string message)
    {
        LastError = message;
        _context?.LogError($"[{_manifest.Id}] {message}");
        return message;
    }

    private sealed record ScriptRequest(
        [property: System.Text.Json.Serialization.JsonPropertyName("id")] long Id,
        [property: System.Text.Json.Serialization.JsonPropertyName("type")] string Type,
        [property: System.Text.Json.Serialization.JsonPropertyName("trigger")] string Trigger,
        [property: System.Text.Json.Serialization.JsonPropertyName("query")] string Query,
        [property: System.Text.Json.Serialization.JsonPropertyName("scopePath")] string? ScopePath);
}
