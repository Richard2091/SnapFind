namespace SnapFind.Platform.Win32;

/// <summary>
/// Registers configurable global launcher hotkey (Alt+Space, Ctrl+Space, Ctrl+Shift+Space, Alt+F)
/// via Win32 RegisterHotKey.
/// </summary>
public sealed class GlobalHotKeyHost : IDisposable
{
    public static IReadOnlyList<string> AvailablePresets { get; } =
    [
        "Alt+Space",
        "Ctrl+Space",
        "Ctrl+Shift+Space",
        "Alt+F"
    ];

    private const int HotKeyId = 0x5346; // "SF"
    private nint _hwnd;
    private bool _registered;

    public event Action? HotKeyPressed;

    public string ActiveHotKeyLabel { get; private set; } = "Alt+Space";

    public static bool TryParseHotKeyPreset(string? preset, out uint modifiers, out uint vk, out string normalizedLabel)
    {
        string key = preset?.Trim() ?? string.Empty;
        if (string.Equals(key, "Alt+Space", StringComparison.OrdinalIgnoreCase))
        {
            modifiers = Win32Native.ModAlt | Win32Native.ModNoRepeat;
            vk = Win32Native.VkSpace;
            normalizedLabel = "Alt+Space";
            return true;
        }

        if (string.Equals(key, "Ctrl+Space", StringComparison.OrdinalIgnoreCase))
        {
            modifiers = Win32Native.ModControl | Win32Native.ModNoRepeat;
            vk = Win32Native.VkSpace;
            normalizedLabel = "Ctrl+Space";
            return true;
        }

        if (string.Equals(key, "Ctrl+Shift+Space", StringComparison.OrdinalIgnoreCase))
        {
            modifiers = Win32Native.ModControl | Win32Native.ModShift | Win32Native.ModNoRepeat;
            vk = Win32Native.VkSpace;
            normalizedLabel = "Ctrl+Shift+Space";
            return true;
        }

        if (string.Equals(key, "Alt+F", StringComparison.OrdinalIgnoreCase))
        {
            modifiers = Win32Native.ModAlt | Win32Native.ModNoRepeat;
            vk = 'F';
            normalizedLabel = "Alt+F";
            return true;
        }

        modifiers = 0;
        vk = 0;
        normalizedLabel = string.Empty;
        return false;
    }

    public bool Register(nint hwnd, string? preferredPreset = null)
    {
        Unregister();
        _hwnd = hwnd;

        if (!string.IsNullOrWhiteSpace(preferredPreset) &&
            TryParseHotKeyPreset(preferredPreset, out uint prefMod, out uint prefVk, out string prefLabel) &&
            Win32Native.RegisterHotKey(hwnd, HotKeyId, prefMod, prefVk))
        {
            _registered = true;
            ActiveHotKeyLabel = prefLabel;
            return true;
        }

        if (Win32Native.RegisterHotKey(hwnd, HotKeyId, Win32Native.ModAlt | Win32Native.ModNoRepeat, Win32Native.VkSpace))
        {
            _registered = true;
            ActiveHotKeyLabel = "Alt+Space";
            return true;
        }

        if (Win32Native.RegisterHotKey(hwnd, HotKeyId, Win32Native.ModControl | Win32Native.ModShift | Win32Native.ModNoRepeat, Win32Native.VkSpace))
        {
            _registered = true;
            ActiveHotKeyLabel = "Ctrl+Shift+Space";
            return true;
        }

        ActiveHotKeyLabel = "快捷键冲突";
        return false;
    }

    public bool ProcessWindowMessage(int msg, nint wParam)
    {
        if (msg == Win32Native.WmHotKey && wParam == HotKeyId)
        {
            HotKeyPressed?.Invoke();
            return true;
        }

        return false;
    }

    public void Unregister()
    {
        if (_registered && _hwnd != 0)
        {
            _ = Win32Native.UnregisterHotKey(_hwnd, HotKeyId);
            _registered = false;
        }
    }

    public void Dispose()
    {
        Unregister();
    }
}
