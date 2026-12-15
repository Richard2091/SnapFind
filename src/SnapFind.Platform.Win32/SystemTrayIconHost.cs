using System.Buffers.Binary;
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
    private const int SmCxSmIcon = 49;
    private const int SmCySmIcon = 50;
    private const uint IconResourceVersion = 0x00030000;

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
        if (_hIcon == 0)
        {
            (_hIcon, _ownsIcon) = LoadAppSmallIcon();
        }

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

    /// <summary>
    /// Swaps the tray icon for the best-fitting frame of an <c>.ico</c> file (e.g. the light/dark brand mark
    /// following the app theme). May be called before <see cref="Initialize"/>; returns false and keeps the
    /// current icon when the data holds no usable frame.
    /// </summary>
    public bool SetIcon(ReadOnlySpan<byte> icoFile)
    {
        if (_disposed) return false;

        int cx = Win32Native.GetSystemMetrics(SmCxSmIcon);
        int cy = Win32Native.GetSystemMetrics(SmCySmIcon);
        nint icon = CreateIconFromIcoFile(icoFile, cx > 0 ? cx : 16, cy > 0 ? cy : 16);
        if (icon == 0) return false;

        nint previous = _hIcon;
        bool ownedPrevious = _ownsIcon;
        _hIcon = icon;
        _ownsIcon = true;

        if (_added && _hwnd != 0)
        {
            var data = CreateData("SnapFind");
            data.UFlags = NifIcon;
            _ = Shell_NotifyIconW(NimModify, ref data);
        }

        if (ownedPrevious && previous != 0)
        {
            _ = Win32Native.DestroyIcon(previous);
        }

        return true;
    }

    /// <summary>Picks the smallest frame at least <paramref name="cx"/> wide (else the largest) and builds an HICON.</summary>
    private static nint CreateIconFromIcoFile(ReadOnlySpan<byte> ico, int cx, int cy)
    {
        if (ico.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(ico[2..]) != 1) return 0;

        int count = BinaryPrimitives.ReadUInt16LittleEndian(ico[4..]);
        int bestEntry = -1;
        int bestScore = int.MaxValue;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + i * 16;
            if (entry + 16 > ico.Length) return 0;

            int width = ico[entry] == 0 ? 256 : ico[entry];
            int score = width >= cx ? width - cx : 1024 + (cx - width);
            if (score < bestScore)
            {
                bestScore = score;
                bestEntry = entry;
            }
        }

        if (bestEntry < 0) return 0;

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(ico[(bestEntry + 8)..]);
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(ico[(bestEntry + 12)..]);
        if (size == 0 || (ulong)offset + size > (ulong)ico.Length) return 0;

        fixed (byte* bits = &ico[(int)offset])
        {
            return Win32Native.CreateIconFromResourceEx(bits, size, true, IconResourceVersion, cx, cy, 0);
        }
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
