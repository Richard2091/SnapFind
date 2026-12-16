using SnapFind.Core.Settings;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class StartupSyncTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("SnapFind-Startup-").FullName;
    private string SettingsPath => Path.Combine(_dir, "settings.jsonc");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FirstLaunch_UsesOnlyConfirmedRegistration(bool registered)
    {
        using var store = new AppSettingsStore(SettingsPath);
        Assert.Equal(registered, store.Load(registered).LaunchAtStartup);
        Assert.Equal(registered, store.Load().LaunchAtStartup);
    }

    [Fact]
    public void Startup_ChangesOnlyTheStartupField_AndKeepsUnknownStatusUntouched()
    {
        const string text = """
            { // 保留我的注释和格式
              "general": { "launchAtStartup": true, "extra": 43 },
              "search": { "recentCount": 7 },
              "extension": { "custom": true }
            }
            """;
        File.WriteAllText(SettingsPath, text);
        using var store = new AppSettingsStore(SettingsPath);
        Assert.True(store.Load(null).LaunchAtStartup);
        Assert.Equal(text, File.ReadAllText(SettingsPath));
        AppSettings current = store.Load(false);
        Assert.False(current.LaunchAtStartup);
        Assert.Equal(7, current.LauncherRecentCount);
        Assert.Equal(text.Replace("Startup\": true", "Startup\": false", StringComparison.Ordinal),
            File.ReadAllText(SettingsPath));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{ "general": "用户数据" }""")]
    public void Startup_DoesNotOverwriteInvalidSettings(string text)
    {
        File.WriteAllText(SettingsPath, text);
        using var store = new AppSettingsStore(SettingsPath);
        _ = store.Load(true);
        Assert.Equal(text, File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void Startup_WhenWritingFails_UsesSystemStateInMemoryOnly()
    {
        const string text = """{"general":{"launchAtStartup":false}}""";
        File.WriteAllText(SettingsPath, text);
        Directory.CreateDirectory(SettingsPath + ".tmp");
        using var store = new AppSettingsStore(SettingsPath);
        Assert.True(store.Load(true).LaunchAtStartup);
        Assert.Equal(text, File.ReadAllText(SettingsPath));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
