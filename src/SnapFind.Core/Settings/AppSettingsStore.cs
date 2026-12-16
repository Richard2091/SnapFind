using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Plugins;
using SnapFind.Core.Themes;

namespace SnapFind.Core.Settings;

/// <summary>
/// Single source of truth for preferences: <c>settings.jsonc</c> (comments + trailing commas allowed).
/// <list type="bullet">
/// <item>Saves are comment-preserving patches: only fields whose value changed are spliced via <see cref="JsoncPatcher"/>.</item>
/// <item><c>settings.schema.json</c> is regenerated next to it on load for editor completion / validation.</item>
/// <item>External edits are hot-reloaded (200 ms debounce); our own writes are recognised by content and never echo back.</item>
/// <item>A legacy flat <c>settings.json</c> is migrated once and kept as <c>settings.json.bak</c>.</item>
/// </list>
/// </summary>
public sealed class AppSettingsStore : IDisposable
{
    public const string SchemaFileName = "settings.schema.json";
    private const string Newline = "\r\n";
    private static readonly TimeSpan ReloadDebounce = TimeSpan.FromMilliseconds(200);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions LegacyOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions SchemaWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _settingsFilePath;
    private readonly string? _legacyJsonPath;
    private readonly Lock _ioLock = new();
    private string? _lastKnownText;
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;

    private sealed record Field(
        string[] Path,
        string Description,
        Func<AppSettings, JsonNode?> Get,
        Func<AppSettings, JsonElement, AppSettings> Set,
        Func<JsonObject> Schema);

    private static readonly Field[] Fields =
    [
        new(["general", "hotKey"], "呼出主搜索框的全局快捷键，可在常规与热键页录制，如 \"Alt+Space\"、\"Ctrl+Shift+K\"",
            s => JsonValue.Create(s.HotKeyPreset),
            (s, e) => s with { HotKeyPreset = ReadString(e) },
            () => new JsonObject { ["type"] = "string", ["examples"] = new JsonArray("Alt+Space", "Ctrl+Space", "Ctrl+Shift+Space", "Alt+F") }),
        new(["general", "doubleCtrlHotKey"], "连按两次 Ctrl 呼出搜索框",
            s => JsonValue.Create(s.EnableDoubleCtrlHotKey),
            (s, e) => s with { EnableDoubleCtrlHotKey = e.GetBoolean() },
            BooleanSchema),
        new(["general", "launchAtStartup"], "开机自启（静默驻留托盘）",
            s => JsonValue.Create(s.LaunchAtStartup),
            (s, e) => s with { LaunchAtStartup = e.GetBoolean() },
            BooleanSchema),
        new(["appearance", "theme"], "主题 ID：" + string.Join(" / ", BuiltInThemes.All.Select(t => t.Id)) + "，或 themes/<主题 ID>/theme.json 中的自定义主题",
            s => JsonValue.Create(s.ThemeId),
            (s, e) => s with { ThemeId = ReadString(e) },
            () => new JsonObject { ["type"] = "string", ["minLength"] = 1, ["examples"] = new JsonArray(BuiltInThemes.All.Select(t => (JsonNode?)JsonValue.Create(t.Id)).ToArray()) }),
        new(["appearance", "colorMode"], "深浅色策略：System（跟随系统）/ Light / Dark",
            s => JsonValue.Create(s.ColorMode.ToString()),
            (s, e) => s with { ColorMode = ReadColorMode(e) },
            () => new JsonObject { ["type"] = "string", ["enum"] = new JsonArray(Enum.GetNames<ThemeColorMode>().Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()) }),
        new(["appearance", "animations"], "界面动效（窗口弹出、选中高亮滑动、列表渐入与平滑滚动）；Windows 关闭“动画效果”时始终停用",
            s => JsonValue.Create(s.EnableAnimations),
            (s, e) => s with { EnableAnimations = e.GetBoolean() },
            BooleanSchema),
        new(["search", "showResultType"], "在快捷搜索结果中显示类型标签",
            s => JsonValue.Create(s.ShowResultType),
            (s, e) => s with { ShowResultType = e.GetBoolean() },
            BooleanSchema),
        new(["search", "enableFolderFilter"], "输入 f: 或 folder: 只搜索文件夹",
            s => JsonValue.Create(s.EnableFolderFilter),
            (s, e) => s with { EnableFolderFilter = e.GetBoolean() },
            BooleanSchema),
        new(["search", "enableFileFilter"], "输入 file: 只搜索文件",
            s => JsonValue.Create(s.EnableFileFilter),
            (s, e) => s with { EnableFileFilter = e.GetBoolean() },
            BooleanSchema),
        new(["search", "enableCalculator"], "输入 = 计算表达式",
            s => JsonValue.Create(s.EnableCalculator),
            (s, e) => s with { EnableCalculator = e.GetBoolean() },
            BooleanSchema),
        new(["search", "enableCommands"], "输入 > 执行命令",
            s => JsonValue.Create(s.EnableCommands),
            (s, e) => s with { EnableCommands = e.GetBoolean() },
            BooleanSchema),
        new(["search", "enableCommonTools"], "启用常用工具，关闭时保留每项工具的开关状态",
            s => JsonValue.Create(s.EnableCommonTools),
            (s, e) => s with { EnableCommonTools = e.GetBoolean() },
            BooleanSchema),
        new(["search", "disabledCommonTools"], "停用的常用工具标识，同一工具的多个别名共用一项",
            s => StringArray(s.DisabledCommonTools),
            (s, e) => s with { DisabledCommonTools = ReadStringArray(e) },
            StringArraySchema),
        new(["search", "favoriteFolders"], "在快速切换、资源管理器快捷菜单与空查询列表顶部显示收藏目录",
            s => StringArray(s.FavoriteFolders),
            (s, e) => s with { FavoriteFolders = ReadStringArray(e) },
            StringArraySchema),
        new(["search", "recentCount"], $"快捷搜索（主搜索框）未输入时显示的最近使用条目数：0 = 不显示，最大 {AppSettings.MaxLauncherRecentCount}",
            s => JsonValue.Create(s.LauncherRecentCount),
            (s, e) => s with { LauncherRecentCount = ReadInt(e) },
            () => new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = AppSettings.MaxLauncherRecentCount }),
        new(["search", "resultLimit"], $"快捷搜索最多显示的结果数，范围 {AppSettings.MinLauncherResultLimit}–{AppSettings.MaxLauncherResultLimit}",
            s => JsonValue.Create(s.LauncherResultLimit),
            (s, e) => s with { LauncherResultLimit = Math.Clamp(e.GetInt32(), AppSettings.MinLauncherResultLimit, AppSettings.MaxLauncherResultLimit) },
            () => new JsonObject { ["type"] = "integer", ["minimum"] = AppSettings.MinLauncherResultLimit, ["maximum"] = AppSettings.MaxLauncherResultLimit }),
        new(["sorting", "categoryPriority"],
            "类型优先级：列出的类型按顺序排在最前，未列出的类型排在其后。可选 Application（应用程序）/ Folder（文件夹）/ File（全部文件）/ Document（文档）/ Image（图片）/ Video（视频）/ Audio（音频）/ Archive（压缩包）/ Executable（可执行程序）/ Code（代码与配置）",
            s => CategoryArray(s.Sorting.CategoryPriority),
            (s, e) => s with { Sorting = s.Sorting with { CategoryPriority = ReadCategoryArray(e) } },
            CategoryArraySchema),
        new(["sorting", "priorityRules"],
            "组内文件优先级。priority 可选 High、Normal 或 Low。pattern 为文件夹绝对路径（可含环境变量），isRegex 为 true 时按名称正则匹配。空数组表示清空规则。",
            s => PriorityRuleArray(s.Sorting.PriorityRules),
            (s, e) => s with { Sorting = s.Sorting with { PriorityRules = ReadPriorityRuleArray(e) } },
            PriorityRuleArraySchema),
        new(["sorting", "deprioritizeHiddenAndSystem"], "将隐藏文件和系统文件排在不常用文件中",
            s => JsonValue.Create(s.Sorting.DeprioritizeHiddenAndSystem),
            (s, e) => s with { Sorting = s.Sorting with { DeprioritizeHiddenAndSystem = e.GetBoolean() } },
            BooleanSchema),
        new(["sorting", "globalRules"],
            "全局排序规则：在每个类型内部及未列出的类型中自上而下逐条比较，写作 \"规则\" 或 \"规则:desc\" / \"规则:asc\"。可选 SmartScore（综合相关度）/ MatchQuality（匹配程度）/ UsageFrequency（使用频率）/ RecentlyUsed（最近使用）/ ModifiedTime（修改时间）/ Name（名称）/ PathDepth（路径层级）",
            s => RuleArray(s.Sorting.GlobalRules),
            (s, e) => s with { Sorting = s.Sorting with { GlobalRules = ReadRuleArray(e) } },
            RuleArraySchema),
        new(["quickSwitch", "enabled"], "打开、保存文件或选择文件夹时显示快速切换侧边栏",
            s => JsonValue.Create(s.EnableQuickSwitch),
            (s, e) => s with { EnableQuickSwitch = e.GetBoolean() },
            BooleanSchema),
        new(["quickSwitch", "showType"], "在快速切换侧边栏中显示类型或来源标签",
            s => JsonValue.Create(s.ShowQuickSwitchType),
            (s, e) => s with { ShowQuickSwitchType = e.GetBoolean() },
            BooleanSchema),
        new(["quickSwitch", "explorerDirectTyping"], "在资源管理器中直接打字即弹出迷你搜索框",
            s => JsonValue.Create(s.EnableExplorerDirectTyping),
            (s, e) => s with { EnableExplorerDirectTyping = e.GetBoolean() },
            BooleanSchema),
        new(["quickSwitch", "blankSpaceDoubleClick"], "双击资源管理器空白处弹出快捷菜单",
            s => JsonValue.Create(s.EnableBlankSpaceDoubleClick),
            (s, e) => s with { EnableBlankSpaceDoubleClick = e.GetBoolean() },
            BooleanSchema),
        new(["plugins", "disabled"], "停用的插件 ID 列表，如 [\"gh-search\"]",
            s => StringArray(s.DisabledPlugins),
            (s, e) => s with { DisabledPlugins = ReadStringArray(e) },
            StringArraySchema),
        new(["plugins", "triggerOverrides"], "触发词覆盖：{ \"插件 ID\": \"新触发词\" }",
            s => StringMap(s.PluginTriggerOverrides),
            (s, e) => s with { PluginTriggerOverrides = ReadStringMap(e) },
            () => new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string", ["pattern"] = "^[A-Za-z0-9][A-Za-z0-9_-]{0,15}$" } }),
    ];

    private static readonly (string Key, string Title)[] Sections =
    [
        ("general", "常规"),
        ("appearance", "外观"),
        ("search", "搜索"),
        ("sorting", "结果排序（也可在设置中心「结果排序」页拖动调整）"),
        ("quickSwitch", "快速切换与资源管理器增强"),
        ("plugins", "第三方插件（plugins/<插件 ID>/，修改后重启 SnapFind 生效）")
    ];

    public AppSettingsStore(string settingsFilePath, string? legacyJsonPath = null)
    {
        _settingsFilePath = settingsFilePath;
        _legacyJsonPath = legacyJsonPath;
    }

    public string FilePath => _settingsFilePath;

    public string SchemaFilePath => Path.Combine(Path.GetDirectoryName(_settingsFilePath) ?? string.Empty, SchemaFileName);

    /// <summary>Why the last <see cref="Load"/> fell back to defaults (syntax error), or null.</summary>
    public string? LastLoadError { get; private set; }

    /// <summary>Raised (on a thread-pool thread) after an external editor saved a valid settings.jsonc.</summary>
    public event Action<AppSettings>? ExternallyChanged;

    /// <summary>Raised when an externally saved settings.jsonc cannot be parsed; the current settings stay active.</summary>
    public event Action<string>? ExternalChangeFailed;

    public AppSettings Load() => Load(registeredStartup: null);

    /// <summary>仅启动时传入已核实的登录启动状态。未能核实时保留配置，外部热重载仍以文件为准。</summary>
    public AppSettings Load(bool? registeredStartup)
    {
        lock (_ioLock)
        {
            TryWriteSchema();

            if (!File.Exists(_settingsFilePath))
            {
                AppSettings initial = TryReadLegacy(out bool migrated) ?? new AppSettings();
                if (registeredStartup is bool enabled) initial = initial with { LaunchAtStartup = enabled };
                initial = Normalize(initial);
                TryWriteAtomic(BuildTemplate(initial));
                if (migrated)
                {
                    TryArchiveLegacy();
                }

                LastLoadError = null;
                return initial;
            }

            string text;
            try
            {
                text = ReadAllTextShared(_settingsFilePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LastLoadError = ex.Message;
                return new AppSettings();
            }

            _lastKnownText = text;
            if (TryParse(text, out AppSettings parsed, out string? error))
            {
                LastLoadError = null;
                if (registeredStartup is bool actual && actual != parsed.LaunchAtStartup)
                {
                    parsed = parsed with { LaunchAtStartup = actual };
                    TrySyncStartup(text, actual);
                }

                return Normalize(parsed);
            }

            LastLoadError = error;
            return new AppSettings();
        }
    }

    private void TrySyncStartup(string text, bool enabled)
    {
        try
        {
            // 无效的上级节点可能含用户数据，不能用新对象覆盖。
            using var doc = JsonDocument.Parse(text, DocumentOptions);
            if (doc.RootElement.TryGetProperty("general", out JsonElement section)
                && section.ValueKind != JsonValueKind.Object) return;

            string updated = JsoncPatcher.SetValue(text, ["general", "launchAtStartup"], JsonValue.Create(enabled));
            if (string.Equals(text, ReadAllTextShared(_settingsFilePath), StringComparison.Ordinal))
            {
                WriteAtomic(updated);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 读取后的修改、文件锁、只读目录不会阻止应用按系统实际状态显示。
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppSettings normalized = Normalize(settings);

        lock (_ioLock)
        {
            string? existing = null;
            try
            {
                existing = File.Exists(_settingsFilePath) ? ReadAllTextShared(_settingsFilePath) : null;
            }
            catch (IOException)
            {
                // Treat as missing; the fresh template below still persists the change.
            }

            string updated;
            if (existing is not null && TryParse(existing, out AppSettings onDisk, out _))
            {
                AppSettings current = Normalize(onDisk);
                updated = existing;
                foreach (Field field in Fields)
                {
                    JsonNode? desired = field.Get(normalized);
                    if (!JsonNode.DeepEquals(desired, field.Get(current)))
                    {
                        updated = JsoncPatcher.SetValue(updated, field.Path, desired);
                    }
                }

                if (string.Equals(updated, existing, StringComparison.Ordinal))
                {
                    return;
                }
            }
            else
            {
                if (existing is not null)
                {
                    BackupCorruptFile();
                }

                updated = BuildTemplate(normalized);
            }

            WriteAtomic(updated);
        }
    }

    public void StartWatching()
    {
        lock (_ioLock)
        {
            if (_watcher is not null) return;

            string dir = Path.GetDirectoryName(Path.GetFullPath(_settingsFilePath))!;
            Directory.CreateDirectory(dir);
            _debounceTimer = new Timer(_ => OnDebouncedChange(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(dir, Path.GetFileName(_settingsFilePath))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = false
            };
            _watcher.Changed += OnFileSystemEvent;
            _watcher.Created += OnFileSystemEvent;
            _watcher.Renamed += OnFileSystemEvent;
            _watcher.EnableRaisingEvents = true;
        }
    }

    public void Dispose()
    {
        lock (_ioLock)
        {
            _watcher?.Dispose();
            _watcher = null;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }

    /// <summary>Parses JSONC text into settings; fields with the wrong type keep their defaults.</summary>
    public static bool TryParse(string text, out AppSettings settings, out string? error)
    {
        settings = new AppSettings();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text, DocumentOptions);
        }
        catch (JsonException ex)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"第 {(ex.LineNumber ?? 0) + 1} 行附近语法错误：{ex.Message}");
            return false;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "根节点必须是对象 { ... }";
                return false;
            }

            if (TryNavigate(doc.RootElement, ["search", "commonTools"], out var legacy) && legacy.ValueKind == JsonValueKind.False)
            {
                // An explicit disabledCommonTools list below takes precedence after the first individual change.
                settings = settings with { DisabledCommonTools = CommonToolRegistry.BuiltIns.Select(tool => tool.Id).ToArray() };
            }
            foreach (Field field in Fields)
            {
                if (!TryNavigate(doc.RootElement, field.Path, out JsonElement el))
                {
                    continue;
                }

                try
                {
                    settings = field.Set(settings, el);
                }
                catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException)
                {
                    // Wrong type for this field: keep its default, keep the rest of the file.
                }
            }
        }

        error = null;
        return true;
    }

    /// <summary>Builds the commented default layout used for first run, migration and corrupt-file recovery.</summary>
    public static string BuildTemplate(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var sb = new StringBuilder();
        sb.Append("// SnapFind 配置文件（JSONC：支持 // 注释与尾逗号）").Append(Newline);
        sb.Append("// · 设置页修改时只会精准替换对应字段，你手写的注释与排版会原样保留。").Append(Newline);
        sb.Append("// · 外部编辑保存后约 200 ms 自动热重载；字段补全与校验见同目录 settings.schema.json。").Append(Newline);
        sb.Append('{').Append(Newline);
        sb.Append("  \"$schema\": \"./").Append(SchemaFileName).Append("\",").Append(Newline);

        for (int s = 0; s < Sections.Length; s++)
        {
            (string key, string title) = Sections[s];
            Field[] fields = Fields.Where(f => f.Path[0] == key).ToArray();
            sb.Append(Newline);
            sb.Append("  // ").Append(title).Append(Newline);
            sb.Append("  \"").Append(key).Append("\": {").Append(Newline);
            for (int i = 0; i < fields.Length; i++)
            {
                Field f = fields[i];
                sb.Append("    // ").Append(f.Description).Append(Newline);
                sb.Append("    \"").Append(f.Path[1]).Append("\": ")
                  .Append(JsoncPatcher.FormatValue(f.Get(settings), "    ", Newline, compact: false));
                sb.Append(i < fields.Length - 1 ? "," : string.Empty).Append(Newline);
            }

            sb.Append("  }").Append(s < Sections.Length - 1 ? "," : string.Empty).Append(Newline);
        }

        sb.Append('}').Append(Newline);
        return sb.ToString();
    }

    /// <summary>JSON Schema generated from the field table (theme IDs and enum names stay in sync with code).</summary>
    public static string BuildSchema()
    {
        var defaults = new AppSettings();
        var properties = new JsonObject
        {
            ["$schema"] = new JsonObject { ["type"] = "string" }
        };

        foreach ((string key, string title) in Sections)
        {
            var sectionProps = new JsonObject();
            foreach (Field f in Fields.Where(f => f.Path[0] == key))
            {
                JsonObject schema = f.Schema();
                schema["description"] = f.Description;
                schema["default"] = f.Get(defaults)?.DeepClone();
                sectionProps[f.Path[1]] = schema;
            }

            properties[key] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = title,
                ["properties"] = sectionProps,
                ["additionalProperties"] = false
            };
        }

        var root = new JsonObject
        {
            ["$schema"] = "http://json-schema.org/draft-07/schema#",
            ["title"] = "SnapFind settings.jsonc",
            ["type"] = "object",
            ["properties"] = properties,
            ["allowTrailingCommas"] = true
        };

        return root.ToJsonString(SchemaWriteOptions) + Newline;
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        if (e is RenamedEventArgs && !string.Equals(e.FullPath, Path.GetFullPath(_settingsFilePath), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            _debounceTimer?.Change(ReloadDebounce, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnDebouncedChange()
    {
        string text;
        try
        {
            text = ReadAllTextShared(_settingsFilePath);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Editor still holds the file: retry shortly.
            try
            {
                _debounceTimer?.Change(ReloadDebounce, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException)
            {
            }

            return;
        }

        lock (_ioLock)
        {
            // Our own patch/write (or a no-op save) — never echo it back.
            if (string.Equals(text, _lastKnownText, StringComparison.Ordinal)) return;
            _lastKnownText = text;
        }

        if (TryParse(text, out AppSettings parsed, out string? error))
        {
            ExternallyChanged?.Invoke(Normalize(parsed));
        }
        else
        {
            ExternalChangeFailed?.Invoke(error ?? "未知错误");
        }
    }

    private AppSettings? TryReadLegacy(out bool migrated)
    {
        migrated = false;
        if (_legacyJsonPath is null || !File.Exists(_legacyJsonPath))
        {
            return null;
        }

        try
        {
            AppSettings? legacy = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_legacyJsonPath), LegacyOptions);
            migrated = legacy is not null;
            return legacy;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private void TryArchiveLegacy()
    {
        try
        {
            File.Move(_legacyJsonPath!, _legacyJsonPath + ".bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Harmless: settings.jsonc now takes precedence anyway.
        }
    }

    private void TryWriteSchema()
    {
        try
        {
            string schema = BuildSchema();
            string path = SchemaFilePath;
            if (File.Exists(path) && string.Equals(File.ReadAllText(path), schema, StringComparison.Ordinal))
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, schema, Utf8NoBom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Schema is an editor convenience only.
        }
    }

    private void BackupCorruptFile()
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            File.Copy(_settingsFilePath, $"{_settingsFilePath}.corrupt-{stamp}.bak", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void TryWriteAtomic(string text)
    {
        try
        {
            WriteAtomic(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void WriteAtomic(string text)
    {
        string? dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _settingsFilePath + ".tmp";
        File.WriteAllText(tempPath, text, Utf8NoBom);
        _lastKnownText = text;
        File.Move(tempPath, _settingsFilePath, overwrite: true);
    }

    private static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static bool TryNavigate(JsonElement root, string[] path, out JsonElement element)
    {
        element = root;
        foreach (string segment in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(segment, out element))
            {
                return false;
            }
        }

        return true;
    }

    private static AppSettings Normalize(AppSettings? raw)
    {
        if (raw is null)
        {
            return new AppSettings();
        }

        // Unknown IDs are kept: they may name a user theme (themes/<id>/theme.json) that is loaded, fixed or
        // added later. ThemeManager falls back to the default theme while it cannot be resolved.
        string themeId = string.IsNullOrWhiteSpace(raw.ThemeId)
            ? BuiltInThemes.DefaultThemeId
            : BuiltInThemes.TryGetById(raw.ThemeId)?.Id ?? raw.ThemeId.Trim();
        string hotkey = string.IsNullOrWhiteSpace(raw.HotKeyPreset) ? "Alt+Space" : raw.HotKeyPreset.Trim();

        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (raw.PluginTriggerOverrides is not null)
        {
            foreach ((string id, string trigger) in raw.PluginTriggerOverrides)
            {
                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(trigger))
                {
                    overrides[id.Trim()] = trigger.Trim();
                }
            }
        }

        return raw with
        {
            ThemeId = themeId,
            HotKeyPreset = hotkey,
            FavoriteFolders = DistinctTrimmed(raw.FavoriteFolders),
            LauncherRecentCount = Math.Clamp(raw.LauncherRecentCount, 0, AppSettings.MaxLauncherRecentCount),
            LauncherResultLimit = Math.Clamp(raw.LauncherResultLimit, AppSettings.MinLauncherResultLimit, AppSettings.MaxLauncherResultLimit),
            DisabledPlugins = DistinctTrimmed(raw.DisabledPlugins),
            DisabledCommonTools = DistinctTrimmed(raw.DisabledCommonTools),
            PluginTriggerOverrides = overrides,
            Sorting = (raw.Sorting ?? new SortingSettings()).Normalize()
        };
    }

    private static string[] DistinctTrimmed(IReadOnlyList<string>? values)
        => values is null
            ? []
            : values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

    private static string ReadString(JsonElement e)
        => e.ValueKind == JsonValueKind.String ? e.GetString()! : throw new InvalidOperationException("Expected string.");

    private static int ReadInt(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Number) throw new InvalidOperationException("Expected number.");
        if (e.TryGetInt32(out int value)) return value;

        // 3.0 / 1e1 / out-of-range numbers: round, then let Normalize clamp to the allowed range.
        double d = e.GetDouble();
        return double.IsFinite(d) ? (int)Math.Clamp(Math.Round(d), int.MinValue, int.MaxValue) : throw new FormatException("Expected finite number.");
    }

    private static ThemeColorMode ReadColorMode(JsonElement e)
        => Enum.TryParse(ReadString(e), ignoreCase: true, out ThemeColorMode mode) && Enum.IsDefined(mode)
            ? mode
            : throw new FormatException("Unknown color mode.");

    private static string[] ReadStringArray(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Expected array.");
        return e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray();
    }

    private static Dictionary<string, string> ReadStringMap(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Expected object.");
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonProperty p in e.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String)
            {
                map[p.Name] = p.Value.GetString()!;
            }
        }

        return map;
    }

    private static JsonArray StringArray(IReadOnlyList<string> values)
        => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    private static JsonObject StringMap(IReadOnlyDictionary<string, string> map)
    {
        var obj = new JsonObject();
        foreach ((string key, string value) in map.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            obj[key] = value;
        }

        return obj;
    }

    private static ResultCategory[] ReadCategoryArray(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Expected array.");
        var categories = new List<ResultCategory>();
        foreach (JsonElement item in e.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String
                && Enum.TryParse(item.GetString(), ignoreCase: true, out ResultCategory category)
                && Enum.IsDefined(category))
            {
                categories.Add(category);
            }
        }

        return [.. categories];
    }

    private static PriorityRule[] ReadPriorityRuleArray(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Expected array.");
        var rules = new List<PriorityRule>();
        foreach (JsonElement item in e.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("priority", out var priority) || priority.ValueKind != JsonValueKind.String ||
                !Enum.TryParse(priority.GetString(), ignoreCase: true, out FilePriority level) || !Enum.IsDefined(level) ||
                !item.TryGetProperty("pattern", out var pattern) || pattern.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(pattern.GetString())) continue;
            if (item.TryGetProperty("isRegex", out var regex) && regex.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                continue;

            rules.Add(new PriorityRule(level, pattern.GetString()!, regex.ValueKind == JsonValueKind.True));
        }

        return [.. rules];
    }

    /// <summary>Rules are written as <c>"Criterion"</c> or <c>"Criterion:asc|desc"</c>; unknown entries are skipped.</summary>
    private static SortRule[] ReadRuleArray(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Expected array.");
        var rules = new List<SortRule>();
        foreach (JsonElement item in e.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) continue;

            string[] parts = item.GetString()!.Split(':', 2, StringSplitOptions.TrimEntries);
            if (!Enum.TryParse(parts[0], ignoreCase: true, out SortCriterion criterion) || !Enum.IsDefined(criterion))
            {
                continue;
            }

            SortDirection direction = SortCatalog.GetDefaultDirection(criterion);
            if (parts.Length == 2 && SortCatalog.IsReversible(criterion))
            {
                if (parts[1].Equals("asc", StringComparison.OrdinalIgnoreCase)) direction = SortDirection.Ascending;
                else if (parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase)) direction = SortDirection.Descending;
            }

            rules.Add(new SortRule(criterion, direction));
        }

        return [.. rules];
    }

    private static string FormatRule(SortRule rule)
        => SortCatalog.IsReversible(rule.Criterion)
            ? rule.Criterion.ToString() + (rule.Direction == SortDirection.Ascending ? ":asc" : ":desc")
            : rule.Criterion.ToString();

    private static JsonArray CategoryArray(IReadOnlyList<ResultCategory> categories)
        => new(categories.Select(c => (JsonNode?)JsonValue.Create(c.ToString())).ToArray());

    private static JsonArray RuleArray(IReadOnlyList<SortRule> rules)
        => new(rules.Select(r => (JsonNode?)JsonValue.Create(FormatRule(r))).ToArray());

    private static JsonArray PriorityRuleArray(IReadOnlyList<PriorityRule> rules)
        => new(rules.Select(rule => new JsonObject
        {
            ["priority"] = rule.Priority.ToString(),
            ["pattern"] = rule.Pattern,
            ["isRegex"] = rule.IsRegex
        }).ToArray());

    private static JsonObject PriorityRuleArraySchema() => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("priority", "pattern"),
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["priority"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("High", "Normal", "Low") },
                ["pattern"] = new JsonObject { ["type"] = "string", ["minLength"] = 1 },
                ["isRegex"] = new JsonObject { ["type"] = "boolean", ["default"] = false }
            }
        }
    };

    private static JsonObject CategoryArraySchema() => new()
    {
        ["type"] = "array",
        ["uniqueItems"] = true,
        ["items"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(SortCatalog.AllCategories.Select(c => (JsonNode?)JsonValue.Create(c.ToString())).ToArray())
        }
    };

    private static JsonObject RuleArraySchema() => new()
    {
        ["type"] = "array",
        ["items"] = new JsonObject
        {
            ["type"] = "string",
            ["enum"] = new JsonArray(SortCatalog.AllCriteria
                .SelectMany(c => SortCatalog.IsReversible(c)
                    ? new[] { c + ":desc", c + ":asc", c.ToString() }
                    : new[] { c.ToString() })
                .Select(s => (JsonNode?)JsonValue.Create(s))
                .ToArray())
        }
    };

    private static JsonObject BooleanSchema() => new() { ["type"] = "boolean" };

    private static JsonObject StringArraySchema() => new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } };
}
