using SnapFind.Core.Settings;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Hooks;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class SettingsAndHotKeyTests
{
    [Fact]
    public void AppSettingsStore_RoundTripsAndRecoversGracefullyFromCorruptJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"SnapFind_Cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string path = Path.Combine(tempDir, "settings.json");

        try
        {
            var store = new AppSettingsStore(path);
            AppSettings defaults = store.Load();
            Assert.Equal(ThemeColorMode.System, defaults.ColorMode);
            Assert.True(defaults.EnableDoubleCtrlHotKey);
            Assert.Empty(defaults.FavoriteFolders);

            var modified = defaults with
            {
                ThemeId = "liquid-glass",
                ColorMode = ThemeColorMode.Light,
                HotKeyPreset = "Ctrl+Space",
                EnableDoubleCtrlHotKey = false,
                FavoriteFolders = [@"D:\Work", @"D:\Work", @"C:\Projects"]
            };
            store.Save(modified);

            AppSettings reloaded = store.Load();
            Assert.Equal("liquid-glass", reloaded.ThemeId);
            Assert.Equal(ThemeColorMode.Light, reloaded.ColorMode);
            Assert.Equal("Ctrl+Space", reloaded.HotKeyPreset);
            Assert.False(reloaded.EnableDoubleCtrlHotKey);
            Assert.Equal(2, reloaded.FavoriteFolders.Count);
            Assert.Contains(@"D:\Work", reloaded.FavoriteFolders);
            Assert.Contains(@"C:\Projects", reloaded.FavoriteFolders);

            File.WriteAllText(path, "{ broken json ###");
            AppSettings recovered = store.Load();
            Assert.Equal(ThemeColorMode.System, recovered.ColorMode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("Alt+Space", true, "Alt+Space")]
    [InlineData("ctrl+space", true, "Ctrl+Space")]
    [InlineData("Ctrl+Shift+Space", true, "Ctrl+Shift+Space")]
    [InlineData("Alt+F", true, "Alt+F")]
    [InlineData("InvalidKey", false, "")]
    public void GlobalHotKeyHost_TryParseHotKeyPreset_ValidatesKnownPresets(
        string preset,
        bool expectedOk,
        string expectedLabel)
    {
        bool ok = GlobalHotKeyHost.TryParseHotKeyPreset(preset, out _, out _, out string label);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedLabel, label);
    }

    [Fact]
    public void DoubleCtrlTracker_DetectsCleanDoubleTap_AndRejectsShortcutsAndAutoRepeat()
    {
        var tracker = new DoubleCtrlTracker();
        const uint vkLCtrl = 0xA2;

        // Clean double tap within 380 ms -> triggers
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 1000));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, false, 1050));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 1200));
        Assert.True(tracker.OnKeyEvent(vkLCtrl, false, 1250));

        // Slow double tap (> 380 ms) -> does not trigger
        tracker.Reset();
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 2000));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, false, 2040));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 2600));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, false, 2640));

        // Ctrl+C followed by clean Ctrl tap -> MUST NOT trigger
        tracker.Reset();
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 3000));
        Assert.False(tracker.OnKeyEvent('C', true, 3020));
        Assert.False(tracker.OnKeyEvent('C', false, 3050));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, false, 3080));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 3150));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, false, 3180));

        // Held Ctrl auto-repeat (multiple key-downs before key-up) -> does not trigger
        tracker.Reset();
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 4000));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, true, 4050));
        Assert.False(tracker.OnKeyEvent(vkLCtrl, false, 4100));
    }
}
