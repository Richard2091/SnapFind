using System.Diagnostics;
using System.Text;

namespace SnapFind.Core.Themes;

/// <summary>A <c>theme.json</c> that failed validation; the theme's last valid version (if any) stays active.</summary>
public sealed record ThemeLoadIssue(string ThemeId, string FilePath, string Message)
{
    public string Format() => $"主题 {ThemeId}：{Message}";
}

/// <summary>
/// User themes under <c>themes/&lt;theme-id&gt;/theme.json</c> with crash-isolated hot reload
/// (docs/ui-and-extensibility.md §2.2):
/// <list type="bullet">
/// <item>Every file is validated in isolation by <see cref="ThemeFileParser"/>; a broken file never replaces the
/// last valid version of that theme, it only raises <see cref="ThemeLoadFailed"/>.</item>
/// <item>The folder is watched with a 200 ms debounce; files whose text did not change (editor double saves,
/// touch, our own scaffold writes) are skipped, so no event echoes back.</item>
/// <item>Folders starting with <c>.</c> or <c>_</c> are ignored (handy for disabling a theme).</item>
/// </list>
/// </summary>
public sealed class UserThemeCatalog : IDisposable
{
    public const string ReadmeFileName = "README.md";

    private static readonly TimeSpan ReloadDebounce = TimeSpan.FromMilliseconds(200);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const string ReadmeText = """
        # SnapFind 自定义主题

        每个主题放在独立子目录 `themes/<主题 ID>/theme.json` 中，保存后约 200 ms 自动热重载，
        并出现在「设置 → 外观与主题」的主题列表里。以 `.` 或 `_` 开头的子目录会被忽略。

        theme.json 示例（`$schema` 提供 VS Code 补全与校验）：

            {
              "$schema": "../theme.schema.json",
              "id": "my-glass",
              "name": "My Custom Glass",
              "base": "liquid-glass",
              "backdrop": "Acrylic",
              "dark": {
                "surfaceBg": "#66181A20",
                "surfaceBorder": "#55FFFFFF",
                "specularHighlight": "#77FFFFFF",
                "accent": "#60CDFF",
                "itemHoverBg": "#22FFFFFF",
                "itemSelectedBg": "#38FFFFFF",
                "textPrimary": "#F8FAFC",
                "textSecondary": "#94A3B8"
              }
            }

        - `id` 可省略；若填写，必须与文件夹名一致，且不能与内置主题重名。
        - `light` / `dark` 至少提供一个；声明的配色块必须包含全部必备 Token：
          surfaceBg、surfaceBorder、specularHighlight、accent、itemHoverBg、itemSelectedBg、textPrimary、textSecondary。
          未声明的外观与可选 Token 沿用 `base` 内置主题。
        - 颜色格式为 #RRGGBB 或 #AARRGGBB（AA 为不透明度）。
        - 保存后若存在语法错误、缺少必备 Token 或颜色无效，SnapFind 会弹出提示并继续使用当前主题，不会崩溃或白屏。
        """;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ThemeDefinition> _themes = [];
    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private bool _disposed;

    private sealed record Entry(string ThemeId, string Text, ThemeDefinition? LastGood);

    private sealed record ScanResult(
        bool Changed,
        IReadOnlyList<ThemeDefinition> Themes,
        IReadOnlyList<ThemeLoadIssue> Issues,
        bool RetryNeeded);

    public UserThemeCatalog(string themesDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(themesDirectory);
        ThemesDirectory = Path.GetFullPath(themesDirectory);
    }

    public string ThemesDirectory { get; }

    /// <summary>Snapshot of every currently valid user theme, ordered by ID.</summary>
    public IReadOnlyList<ThemeDefinition> Themes
    {
        get
        {
            lock (_lock)
            {
                return _themes;
            }
        }
    }

    /// <summary>Raised (on a thread-pool thread) when a rescan added, changed or removed at least one valid theme.</summary>
    public event Action<IReadOnlyList<ThemeDefinition>>? ThemesChanged;

    /// <summary>Raised (on a thread-pool thread) for each changed <c>theme.json</c> that failed validation.</summary>
    public event Action<ThemeLoadIssue>? ThemeLoadFailed;

    /// <summary>Initial synchronous scan. Returns the files that failed validation; raises no events.</summary>
    public IReadOnlyList<ThemeLoadIssue> Load() => Rescan().Issues;

    /// <summary>Rescans now and raises <see cref="ThemeLoadFailed"/> / <see cref="ThemesChanged"/> synchronously.</summary>
    public void Refresh() => Raise(Rescan());

    public ThemeDefinition? TryGet(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        string trimmed = id.Trim();
        return Themes.FirstOrDefault(t => string.Equals(t.Id, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public void StartWatching()
    {
        lock (_lock)
        {
            if (_watcher is not null || _disposed) return;

            Directory.CreateDirectory(ThemesDirectory);
            _debounceTimer = new Timer(_ => OnDebouncedChange(), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(ThemesDirectory)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName |
                               NotifyFilters.Size | NotifyFilters.CreationTime,
                IncludeSubdirectories = true
            };
            _watcher.Changed += OnFileSystemEvent;
            _watcher.Created += OnFileSystemEvent;
            _watcher.Deleted += OnFileSystemEvent;
            _watcher.Renamed += OnFileSystemEvent;
            _watcher.Error += (_, _) => ScheduleReload();
            _watcher.EnableRaisingEvents = true;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _watcher?.Dispose();
            _watcher = null;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
        }
    }

    /// <summary>Writes the README (once) and keeps <c>theme.schema.json</c> in sync with the token table.</summary>
    public static void WriteScaffold(string themesDirectory)
    {
        try
        {
            Directory.CreateDirectory(themesDirectory);

            string readme = Path.Combine(themesDirectory, ReadmeFileName);
            if (!File.Exists(readme))
            {
                File.WriteAllText(readme, ReadmeText.ReplaceLineEndings("\r\n"), Utf8NoBom);
            }

            string schemaPath = Path.Combine(themesDirectory, ThemeFileParser.SchemaFileName);
            string schema = ThemeFileParser.BuildSchema();
            if (!File.Exists(schemaPath) || !string.Equals(File.ReadAllText(schemaPath), schema, StringComparison.Ordinal))
            {
                File.WriteAllText(schemaPath, schema, Utf8NoBom);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Documentation / editor convenience only.
        }
    }

    private ScanResult Rescan()
    {
        lock (_lock)
        {
            var issues = new List<ThemeLoadIssue>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool changed = false;
            bool retry = false;

            foreach ((string themeId, string filePath) in EnumerateThemeFiles())
            {
                string text;
                try
                {
                    var info = new FileInfo(filePath);
                    if (info.Length > ThemeFileParser.MaxFileBytes)
                    {
                        seen.Add(filePath);
                        RecordFailure(themeId, filePath, $"<too large:{info.Length}>", $"文件过大（超过 {ThemeFileParser.MaxFileBytes / 1024} KB）", issues);
                        continue;
                    }

                    text = ReadAllTextShared(filePath);
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An editor still holds the file: keep what we have and look again shortly.
                    seen.Add(filePath);
                    retry = true;
                    continue;
                }

                seen.Add(filePath);
                if (_entries.TryGetValue(filePath, out Entry? existing) && string.Equals(existing.Text, text, StringComparison.Ordinal))
                {
                    continue;
                }

                ThemeParseResult result = ThemeFileParser.Parse(text, themeId, filePath);
                if (result.Theme is { } theme)
                {
                    _entries[filePath] = new Entry(themeId, text, theme);
                    changed = true;
                }
                else
                {
                    RecordFailure(themeId, filePath, text, result.ErrorSummary, issues);
                }
            }

            foreach (string removed in _entries.Keys.Where(k => !seen.Contains(k)).ToArray())
            {
                changed |= _entries[removed].LastGood is not null;
                _ = _entries.Remove(removed);
            }

            if (changed)
            {
                _themes = _entries.Values
                    .Select(e => e.LastGood)
                    .OfType<ThemeDefinition>()
                    .OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }

            return new ScanResult(changed, _themes, issues, retry);
        }
    }

    private void RecordFailure(string themeId, string filePath, string text, string message, List<ThemeLoadIssue> issues)
    {
        if (_entries.TryGetValue(filePath, out Entry? existing) && string.Equals(existing.Text, text, StringComparison.Ordinal))
        {
            return;
        }

        // Keep the last valid version of this theme: a broken save must never blank the active theme.
        _entries[filePath] = new Entry(themeId, text, existing?.LastGood);
        issues.Add(new ThemeLoadIssue(themeId, filePath, message));
    }

    private IEnumerable<(string ThemeId, string FilePath)> EnumerateThemeFiles()
    {
        string[] dirs;
        try
        {
            dirs = Directory.Exists(ThemesDirectory) ? Directory.GetDirectories(ThemesDirectory) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            dirs = [];
        }

        foreach (string dir in dirs.Order(StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(dir);
            if (name.Length == 0 || name[0] is '.' or '_')
            {
                continue;
            }

            string file = Path.Combine(dir, ThemeFileParser.FileName);
            if (File.Exists(file))
            {
                yield return (name, file);
            }
        }
    }

    private void OnFileSystemEvent(object sender, FileSystemEventArgs e)
    {
        // Root-level scaffold files are ours and never affect the theme list.
        if (string.Equals(Path.GetDirectoryName(e.FullPath), ThemesDirectory, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(e.Name, ReadmeFileName, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(e.Name, ThemeFileParser.SchemaFileName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        ScheduleReload();
    }

    private void ScheduleReload()
    {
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
        lock (_lock)
        {
            if (_disposed) return;
        }

        ScanResult result;
        try
        {
            result = Rescan();
        }
        catch (Exception ex)
        {
            // Timer thread: never let an unexpected file-system failure crash the app.
            Debug.WriteLine($"[SnapFind.Themes] Rescan failed: {ex}");
            ScheduleReload();
            return;
        }

        if (result.RetryNeeded)
        {
            ScheduleReload();
        }

        Raise(result);
    }

    private void Raise(ScanResult result)
    {
        // Runs on a timer thread: a throwing subscriber must never take the process down.
        foreach (ThemeLoadIssue issue in result.Issues)
        {
            try
            {
                ThemeLoadFailed?.Invoke(issue);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SnapFind.Themes] ThemeLoadFailed handler threw: {ex}");
            }
        }

        if (result.Changed)
        {
            try
            {
                ThemesChanged?.Invoke(result.Themes);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[SnapFind.Themes] ThemesChanged handler threw: {ex}");
            }
        }
    }

    private static string ReadAllTextShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
