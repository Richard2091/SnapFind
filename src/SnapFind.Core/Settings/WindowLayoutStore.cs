using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapFind.Core.Settings;

/// <summary>Launcher placement: position and width, plus the height the results list may grow to.</summary>
public sealed record LauncherLayout
{
    public double? Left { get; init; }
    public double? Top { get; init; }
    public double? Width { get; init; }

    /// <summary>Max height of the results list; the window itself still sizes to its content.</summary>
    public double? ResultsHeight { get; init; }
}

/// <summary>Settings Center restore bounds (not the maximized bounds) and whether it was maximized.</summary>
public sealed record SettingsWindowLayout
{
    public double? Left { get; init; }
    public double? Top { get; init; }
    public double? Width { get; init; }
    public double? Height { get; init; }
    public bool Maximized { get; init; }
}

/// <summary>Quick Switch is docked to the file dialog, so only its width is the user's to choose.</summary>
public sealed record QuickSwitchLayout
{
    public double? Width { get; init; }
}

/// <summary>Remembered window geometry, all in WPF device-independent pixels.</summary>
public sealed record WindowLayout
{
    public LauncherLayout Launcher { get; init; } = new();
    public SettingsWindowLayout Settings { get; init; } = new();
    public QuickSwitchLayout QuickSwitch { get; init; } = new();
}

/// <summary>
/// Persists window geometry to <c>window-layout.json</c>, separate from the hand-edited <c>settings.jsonc</c>
/// so that dragging a window never rewrites (or hot-reloads) the user's config file.
/// Values that are not finite and positive (where a size is expected) are dropped on load.
/// </summary>
public sealed class WindowLayoutStore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly Lock _lock = new();
    private WindowLayout _current = new();

    public WindowLayoutStore(string filePath)
    {
        _filePath = filePath;
    }

    public string FilePath => _filePath;

    public WindowLayout Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    public WindowLayout Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_filePath))
                {
                    WindowLayout? parsed = JsonSerializer.Deserialize<WindowLayout>(File.ReadAllText(_filePath), Options);
                    _current = Sanitize(parsed);
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Geometry is a convenience: a damaged file just means default placement.
                _current = new WindowLayout();
            }

            return _current;
        }
    }

    /// <summary>Applies <paramref name="change"/> and writes the file when anything actually changed.</summary>
    public void Update(Func<WindowLayout, WindowLayout> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_lock)
        {
            WindowLayout next = Sanitize(change(_current));
            if (next == _current)
            {
                return;
            }

            _current = next;
            try
            {
                string? dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tempPath = _filePath + ".tmp";
                File.WriteAllText(tempPath, Serialize(next), Utf8NoBom);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep the in-memory value; the next successful update persists it.
            }
        }
    }

    private static string Serialize(WindowLayout layout) => JsonSerializer.Serialize(layout, Options) + "\r\n";

    private static WindowLayout Sanitize(WindowLayout? raw)
    {
        if (raw is null)
        {
            return new WindowLayout();
        }

        LauncherLayout launcher = raw.Launcher ?? new LauncherLayout();
        SettingsWindowLayout settings = raw.Settings ?? new SettingsWindowLayout();
        QuickSwitchLayout quickSwitch = raw.QuickSwitch ?? new QuickSwitchLayout();

        return new WindowLayout
        {
            Launcher = launcher with
            {
                Left = Coordinate(launcher.Left),
                Top = Coordinate(launcher.Top),
                Width = Size(launcher.Width),
                ResultsHeight = Size(launcher.ResultsHeight)
            },
            Settings = settings with
            {
                Left = Coordinate(settings.Left),
                Top = Coordinate(settings.Top),
                Width = Size(settings.Width),
                Height = Size(settings.Height)
            },
            QuickSwitch = quickSwitch with { Width = Size(quickSwitch.Width) }
        };
    }

    private static double? Coordinate(double? value) => value is { } v && double.IsFinite(v) ? Math.Round(v, 1) : null;

    private static double? Size(double? value) => value is { } v && double.IsFinite(v) && v > 0 ? Math.Round(v, 1) : null;
}
