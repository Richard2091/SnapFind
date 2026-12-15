using System.Text.Json;
using System.Text.Json.Serialization;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Themes;

namespace SnapFind.Core.Settings;

/// <summary>
/// Atomic JSON reader/writer for <see cref="AppSettings"/>.
/// </summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;
    private readonly Lock _ioLock = new();

    public AppSettingsStore(string settingsFilePath)
    {
        _settingsFilePath = settingsFilePath;
    }

    public string FilePath => _settingsFilePath;

    public AppSettings Load()
    {
        lock (_ioLock)
        {
            if (!File.Exists(_settingsFilePath))
            {
                return new AppSettings();
            }

            try
            {
                string json = File.ReadAllText(_settingsFilePath);
                AppSettings? loaded = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions);
                return Normalize(loaded);
            }
            catch
            {
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppSettings normalized = Normalize(settings);

        lock (_ioLock)
        {
            string? dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(normalized, SerializerOptions);
            string tempPath = _settingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
    }

    private static AppSettings Normalize(AppSettings? raw)
    {
        if (raw is null)
        {
            return new AppSettings();
        }

        string themeId = BuiltInThemes.GetById(raw.ThemeId).Id;
        string hotkey = string.IsNullOrWhiteSpace(raw.HotKeyPreset) ? "Alt+Space" : raw.HotKeyPreset.Trim();
        IReadOnlyList<string> favorites = raw.FavoriteFolders is null
            ? []
            : raw.FavoriteFolders
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Select(f => f.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

        return raw with
        {
            ThemeId = themeId,
            HotKeyPreset = hotkey,
            FavoriteFolders = favorites,
            Sorting = (raw.Sorting ?? new SortingSettings()).Normalize()
        };
    }
}
