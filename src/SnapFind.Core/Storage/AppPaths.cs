namespace SnapFind.Core.Storage;

public sealed class AppPaths
{
    public string DataDirectory { get; }
    public bool IsPortable { get; }
    public string FrecencyDbPath => Path.Combine(DataDirectory, "frecency.db");
    public string SettingsFilePath => Path.Combine(DataDirectory, "settings.jsonc");
    public string LegacySettingsFilePath => Path.Combine(DataDirectory, "settings.json");
    public string WindowLayoutFilePath => Path.Combine(DataDirectory, "window-layout.json");
    public string LogsDirectory => Path.Combine(DataDirectory, "logs");
    public string ThemesDirectory => Path.Combine(DataDirectory, "themes");
    public string PluginsDirectory => Path.Combine(DataDirectory, "plugins");

    public AppPaths(string? overrideDataDirectory = null, string? baseDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideDataDirectory))
        {
            DataDirectory = overrideDataDirectory;
            IsPortable = true;
            return;
        }

        string appBase = baseDirectory ?? AppContext.BaseDirectory;
        IsPortable = File.Exists(Path.Combine(appBase, "portable.flag"));
        DataDirectory = IsPortable
            ? Path.Combine(appBase, "data")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapFind");
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(ThemesDirectory);
        Directory.CreateDirectory(PluginsDirectory);
    }
}
