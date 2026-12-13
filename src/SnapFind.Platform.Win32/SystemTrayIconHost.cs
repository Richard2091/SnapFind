using System.Runtime.InteropServices;

namespace SnapFind.Platform.Win32;

/// <summary>
/// Lightweight Win32 Shell_NotifyIconW tray icon without pulling System.Windows.Forms.
/// </summary>
public sealed unsafe partial class SystemTrayIconHost : IDisposable
{
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint WmTrayCallback = Win32Native.WmApp + 0x42;
    private const uint TrayIconId = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconDataW
    {
        public uint CbSize;
        public nint HWnd;
        public uint UId;
        public uint UFlags;
        public uint UCallbackMessage;
        public nint HIcon;
        public fixed char SzTip[128];
    }

    [LibraryImport("shell32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconDataW lpData);

    private nint _hwnd;
    private nint _hIcon;
    private bool _ownsIcon;
    private bool _added;
    private bool _disposed;

    public event Action? LeftClick;
    public event Action? RightClick;

    public bool Initialize(nint hwnd, string tooltip = "SnapFind")
    {
        if (hwnd == 0 || _added)
        {
            return false;
        }

        _hwnd = hwnd;
        (_hIcon, _ownsIcon) = LoadAppSmallIcon();

        var data = CreateData(tooltip);
        _added = Shell_NotifyIconW(NimAdd, ref data);
        return _added;
    }

    public void UpdateTooltip(string tooltip)
    {
        if (!_added || _hwnd == 0) return;
        var data = CreateData(tooltip);
        data.UFlags = NifTip;
        _ = Shell_NotifyIconW(NimModify, ref data);
    }

    public bool ProcessWindowMessage(int msg, nint lParam)
    {
        if (!_added || (uint)msg != WmTrayCallback)
        {
            return false;
        }

        int mouseMsg = unchecked((int)(lParam & 0xFFFF));
        if (mouseMsg is Win32Native.WmLButtonUp or Win32Native.WmLButtonDblClk)
        {
            LeftClick?.Invoke();
            return true;
        }

        if (mouseMsg == Win32Native.WmRButtonUp)
        {
            RightClick?.Invoke();
            return true;
        }

        return false;
    }

    private NotifyIconDataW CreateData(string tooltip)
    {
        var data = new NotifyIconDataW
        {
            CbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
            HWnd = _hwnd,
            UId = TrayIconId,
            UFlags = NifMessage | NifIcon | NifTip,
            UCallbackMessage = WmTrayCallback,
            HIcon = _hIcon
        };

        string safeTip = string.IsNullOrEmpty(tooltip) ? "SnapFind" : tooltip;
        int len = Math.Min(safeTip.Length, 127);
        for (int i = 0; i < len; i++)
        {
            data.SzTip[i] = safeTip[i];
        }

        data.SzTip[len] = '\0';
        return data;
    }

    private static (nint Icon, bool OwnsHandle) LoadAppSmallIcon()
    {
        string? exePath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(exePath))
        {
            var shfi = new Win32Native.ShFileInfoW();
            nint ok = Win32Native.SHGetFileInfoW(
                exePath,
                0,
                ref shfi,
                (uint)Marshal.SizeOf<Win32Native.ShFileInfoW>(),
                Win32Native.ShgfiIcon | Win32Native.ShgfiSmallIcon);
            if (ok != 0 && shfi.hIcon != 0)
            {
                return (shfi.hIcon, true);
            }
        }

        return (Win32Native.LoadIconW(0, 32512), false); // IDI_APPLICATION
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_added && _hwnd != 0)
        {
            var data = new NotifyIconDataW
            {
                CbSize = (uint)Marshal.SizeOf<NotifyIconDataW>(),
                HWnd = _hwnd,
                UId = TrayIconId
            };
            _ = Shell_NotifyIconW(NimDelete, ref data);
            _added = false;
        }

        if (_ownsIcon && _hIcon != 0)
        {
            _ = Win32Native.DestroyIcon(_hIcon);
            _hIcon = 0;
            _ownsIcon = false;
        }
    }
}
