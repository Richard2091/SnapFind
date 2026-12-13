namespace SnapFind.Platform.Win32;

/// <summary>
/// Registers global launcher hotkey (Alt+Space, with Ctrl+Shift+Space fallback) via Win32 RegisterHotKey.
/// </summary>
public sealed class GlobalHotKeyHost : IDisposable
{
    private const int HotKeyId = 0x5346; // "SF"
    private nint _hwnd;
    private bool _registered;

    public event Action? HotKeyPressed;

    public string ActiveHotKeyLabel { get; private set; } = "Alt+Space";

    public bool Register(nint hwnd)
    {
        Unregister();
        _hwnd = hwnd;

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
