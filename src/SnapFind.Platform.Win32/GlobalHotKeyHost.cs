using System.Windows.Input;

namespace SnapFind.Platform.Win32;

/// <summary>使用两个注册编号交替替换全局快捷键，注册或写入失败时原组合仍然可用。</summary>
public sealed class GlobalHotKeyHost : IDisposable
{
    private const int FirstId = 0x5346;
    private readonly Func<nint, int, uint, uint, bool> _register;
    private readonly Func<nint, int, bool> _unregister;
    private int _activeId;
    private nint _hwnd;

    public GlobalHotKeyHost() : this(Win32Native.RegisterHotKey, Win32Native.UnregisterHotKey) { }

    internal GlobalHotKeyHost(Func<nint, int, uint, uint, bool> register, Func<nint, int, bool> unregister)
    {
        _register = register;
        _unregister = unregister;
    }

    public event Action? HotKeyPressed;
    public string ActiveHotKeyLabel { get; private set; } = "Alt+Space";

    public static bool TryParseHotKeyPreset(string? preset, out uint modifiers, out uint vk, out string normalizedLabel)
    {
        modifiers = vk = 0;
        normalizedLabel = string.Empty;
        if (string.IsNullOrWhiteSpace(preset)) return false;
        string[] tokens = preset.Split('+', StringSplitOptions.TrimEntries);
        if (tokens.Length is < 2 or > 5) return false;

        var mods = ModifierKeys.None;
        foreach (string token in tokens.AsSpan(0, tokens.Length - 1))
        {
            ModifierKeys modifier = token.ToUpperInvariant() switch
            {
                "CTRL" or "CONTROL" => ModifierKeys.Control,
                "SHIFT" => ModifierKeys.Shift,
                "ALT" => ModifierKeys.Alt,
                "WIN" or "WINDOWS" => ModifierKeys.Windows,
                _ => ModifierKeys.None
            };
            if (modifier == ModifierKeys.None || mods.HasFlag(modifier)) return false;
            mods |= modifier;
        }

        string name = tokens[^1];
        if (name.Length == 1 && char.IsAsciiDigit(name[0])) name = "D" + name;
        if (name.Length == 0 || !name.All(char.IsAsciiLetterOrDigit) || !char.IsAsciiLetter(name[0])
            || !Enum.TryParse(name, true, out Key key) || !TryFormat(mods, key, out normalizedLabel))
            return false;

        modifiers = (uint)mods | Win32Native.ModNoRepeat;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return true;
    }

    public static bool TryFormat(ModifierKeys modifiers, Key key, out string label)
    {
        label = string.Empty;
        if (modifiers == ModifierKeys.None || (modifiers & ~(ModifierKeys.Alt | ModifierKeys.Control |
            ModifierKeys.Shift | ModifierKeys.Windows)) != 0) return false;

        // 避开系统保留键和程序已有的固定快捷操作。制表键和退出键始终保留给移焦与取消。
        if (key is Key.F12 or Key.Tab or Key.Escape
            || (modifiers == ModifierKeys.Control && key is Key.G or Key.C or Key.D or Key.T or Key.Enter)
            || (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Enter)
            || (modifiers == ModifierKeys.Alt && key is Key.F4 or Key.Enter)) return false;

        string? name = key switch
        {
            >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
            >= Key.A and <= Key.Z or >= Key.F1 and <= Key.F24 or >= Key.NumPad0 and <= Key.Divide => key.ToString(),
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Enter => "Enter",
            Key.Space or Key.Insert or Key.Delete or Key.Left or Key.Right or Key.Up or Key.Down
                or Key.Home or Key.End or Key.Back or Key.Pause => key.ToString(),
            _ => null
        };
        if (name is null) return false;
        label = FormatModifiers(modifiers) + name;
        return true;
    }

    public static string FormatModifiers(ModifierKeys modifiers)
        => (modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "")
         + (modifiers.HasFlag(ModifierKeys.Alt) ? "Alt+" : "")
         + (modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "")
         + (modifiers.HasFlag(ModifierKeys.Windows) ? "Win+" : "");

    public bool Register(nint hwnd, string? preferredPreset = null)
    {
        if (TryReplace(hwnd, preferredPreset ?? "Alt+Space")) return true;
        if (_activeId != 0) return false;
        if (TryReplace(hwnd, "Alt+Space") || TryReplace(hwnd, "Ctrl+Shift+Space")) return true;
        ActiveHotKeyLabel = "快捷键冲突";
        return false;
    }

    public bool TryReplace(nint hwnd, string preset, Action? persist = null)
    {
        if (hwnd == 0 || !TryParseHotKeyPreset(preset, out uint mods, out uint key, out string label)) return false;
        if (_activeId != 0 && _hwnd == hwnd && label == ActiveHotKeyLabel)
        {
            persist?.Invoke();
            return true;
        }

        int nextId = _activeId == FirstId ? FirstId + 1 : FirstId;
        if (!_register(hwnd, nextId, mods, key)) return false;
        try
        {
            persist?.Invoke();
        }
        catch
        {
            _ = _unregister(hwnd, nextId);
            throw;
        }

        Unregister();
        _activeId = nextId;
        _hwnd = hwnd;
        ActiveHotKeyLabel = label;
        return true;
    }

    public bool ProcessWindowMessage(int msg, nint wParam)
    {
        if (msg != Win32Native.WmHotKey || _activeId == 0 || wParam != _activeId) return false;
        HotKeyPressed?.Invoke();
        return true;
    }

    public void Unregister()
    {
        if (_activeId == 0) return;
        _ = _unregister(_hwnd, _activeId);
        _activeId = 0;
    }

    public void Dispose() => Unregister();
}
