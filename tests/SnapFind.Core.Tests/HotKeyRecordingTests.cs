using System.Windows.Input;
using SnapFind.Core.Settings;
using SnapFind.Platform.Win32;
using Xunit;

namespace SnapFind.Core.Tests;

public sealed class HotKeyRecordingTests
{
    [Theory]
    [InlineData("ctrl+alt+k", "Ctrl+Alt+K", 0x4003, 0x4B)]
    [InlineData("Shift + Control + 8", "Ctrl+Shift+8", 0x4006, 0x38)]
    [InlineData("alt+F7", "Alt+F7", 0x4001, 0x76)]
    [InlineData("Win+Shift+X", "Shift+Win+X", 0x400C, 0x58)]
    [InlineData("Ctrl+Alt+Shift+Win+PageDown", "Ctrl+Alt+Shift+Win+PageDown", 0x400F, 0x22)]
    [InlineData("ctrl+Space", "Ctrl+Space", 0x4002, 0x20)]
    public void HotKey_ParsesSupportedKeys(string raw, string label, uint modifiers, uint key)
    {
        Assert.True(GlobalHotKeyHost.TryParseHotKeyPreset(raw, out uint mods, out uint vk, out string display));
        Assert.Equal((modifiers, key, label), (mods, vk, display));
        Assert.True(GlobalHotKeyHost.TryFormat((ModifierKeys)(mods & 15), KeyInterop.KeyFromVirtualKey((int)vk), out string recorded));
        Assert.Equal(label, recorded);
    }

    [Theory]
    [InlineData("K")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Win+LeftCtrl")]
    [InlineData("Alt+Tab")]
    [InlineData("Ctrl+Ctrl+K")]
    [InlineData("Ctrl+G")]
    [InlineData("Ctrl+D")]
    [InlineData("Ctrl+C")]
    [InlineData("Ctrl+Shift+Enter")]
    [InlineData("Ctrl++A")]
    [InlineData("Alt+F4")]
    [InlineData("Shift+Escape")]
    [InlineData("Alt+F12")]
    [InlineData("Ctrl+65")]
    [InlineData("Ctrl+what")]
    public void HotKey_RejectsInvalidOrReservedCombinations(string raw)
        => Assert.False(GlobalHotKeyHost.TryParseHotKeyPreset(raw, out _, out _, out _));

    [Fact]
    public void FailedRegistrationAndFailedWrite_LeaveOldHotKeyActive()
    {
        var registered = new HashSet<int>();
        using var host = new GlobalHotKeyHost(
            (_, id, _, key) => key != 'M' && registered.Add(id),
            (_, id) => registered.Remove(id));
        Assert.True(host.Register(1, "Alt+Space"));
        int original = Assert.Single(registered);
        bool saved = false;
        Assert.False(host.TryReplace(1, "Ctrl+Alt+M", () => saved = true));
        Assert.False(saved);
        Assert.Throws<IOException>(() => host.TryReplace(1, "Ctrl+Alt+K", () =>
        {
            Assert.Equal(2, registered.Count);
            throw new IOException("写入失败");
        }));
        Assert.Equal(original, Assert.Single(registered));
        Assert.Equal("Alt+Space", host.ActiveHotKeyLabel);
        Assert.True(host.ProcessWindowMessage(0x312, original));
        Assert.True(host.TryReplace(1, "Ctrl+Alt+K", () => saved = true));
        Assert.True(saved);
        Assert.Equal("Ctrl+Alt+K", host.ActiveHotKeyLabel);
        Assert.False(host.ProcessWindowMessage(0x312, original));
        Assert.True(host.ProcessWindowMessage(0x312, Assert.Single(registered)));
    }

    [Fact]
    public void CustomShortcut_RoundTripsInExistingSettingsFile()
    {
        var dir = Directory.CreateTempSubdirectory("SnapFind-HotKey-");
        try
        {
            using var store = new AppSettingsStore(Path.Combine(dir.FullName, "settings.jsonc"));
            AppSettings settings = store.Load();
            store.Save(settings with { HotKeyPreset = "Ctrl+Alt+K" });
            Assert.Equal("Ctrl+Alt+K", store.Load().HotKeyPreset);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
