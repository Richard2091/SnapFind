using System.Runtime.InteropServices;

namespace SnapFind.Platform.Win32;

public enum SnapFindBackdropKind
{
    Acrylic = 0,
    Mica = 1
}

/// <summary>
/// Configures native hardware DWM backdrops on Win11 (22000+) and Win10 Acrylic with drag-lag mitigation.
/// </summary>
public static unsafe class DwmBackdropHelper
{
    // ABGR tints (0xAABBGGRR) for Win10 Acrylic/Blur fallback in both Dark and Light modes
    private const uint Win10AcrylicDarkTintAbgr = 0xCC1F1714;
    private const uint Win10BlurDarkTintAbgr = 0xE61F1714;
    private const uint Win10AcrylicLightTintAbgr = 0xDCFBF8F5;
    private const uint Win10BlurLightTintAbgr = 0xEEFBF8F5;

    public static bool IsWindows11OrGreater => Environment.OSVersion.Version.Build >= 22000;

    public static void ApplyDarkTitleBar(nint hwnd, bool darkMode)
    {
        if (hwnd == 0) return;
        int dark = darkMode ? 1 : 0;
        _ = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    public static void ApplyBackdrop(nint hwnd, SnapFindBackdropKind kind = SnapFindBackdropKind.Acrylic, bool darkMode = true)
    {
        if (hwnd == 0) return;

        int dark = darkMode ? 1 : 0;
        _ = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

        var margins = new Win32Native.Margins { LeftWidth = -1, RightWidth = -1, TopHeight = -1, BottomHeight = -1 };
        _ = Win32Native.DwmExtendFrameIntoClientArea(hwnd, ref margins);

        if (IsWindows11OrGreater)
        {
            int cornerPref = Win32Native.DwmwcpRound;
            _ = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DwmwaWindowCornerPreference, ref cornerPref, sizeof(int));

            int backdrop = kind == SnapFindBackdropKind.Mica
                ? Win32Native.DwmsbtMainWindow
                : Win32Native.DwmsbtTransientWindow;
            _ = Win32Native.DwmSetWindowAttribute(hwnd, Win32Native.DwmwaSystemBackdropType, ref backdrop, sizeof(int));
        }
        else
        {
            uint acrylicTint = darkMode ? Win10AcrylicDarkTintAbgr : Win10AcrylicLightTintAbgr;
            SetWin10Accent(hwnd, Win32Native.AccentEnableAcrylicBlurBehind, acrylicTint);
        }
    }

    /// <summary>
    /// Mitigates the Win10 Acrylic drag stutter by temporarily downgrading during WM_ENTERSIZEMOVE.
    /// </summary>
    public static void HandleSizeMoveMessage(
        nint hwnd,
        int msg,
        SnapFindBackdropKind kind = SnapFindBackdropKind.Acrylic,
        bool darkMode = true)
    {
        if (IsWindows11OrGreater || hwnd == 0) return;

        if (msg == Win32Native.WmEnterSizeMove)
        {
            uint blurTint = darkMode ? Win10BlurDarkTintAbgr : Win10BlurLightTintAbgr;
            SetWin10Accent(hwnd, Win32Native.AccentEnableBlurBehind, blurTint);
        }
        else if (msg == Win32Native.WmExitSizeMove)
        {
            int state = kind == SnapFindBackdropKind.Acrylic
                ? Win32Native.AccentEnableAcrylicBlurBehind
                : Win32Native.AccentEnableBlurBehind;
            uint acrylicTint = darkMode ? Win10AcrylicDarkTintAbgr : Win10AcrylicLightTintAbgr;
            SetWin10Accent(hwnd, state, acrylicTint);
        }
    }

    private static void SetWin10Accent(nint hwnd, int accentState, uint gradientAbgr)
    {
        var accent = new Win32Native.AccentPolicy
        {
            AccentState = accentState,
            AccentFlags = 2,
            GradientColor = gradientAbgr,
            AnimationId = 0
        };

        int size = Marshal.SizeOf<Win32Native.AccentPolicy>();
        var data = new Win32Native.WindowCompositionAttributeData
        {
            Attribute = Win32Native.WcaAccentPolicy,
            SizeOfData = size,
            Data = (nint)(&accent)
        };

        _ = Win32Native.SetWindowCompositionAttribute(hwnd, ref data);
    }

    /// <summary>
    /// Work area (taskbar excluded) of the monitor nearest to <paramref name="hwnd"/>, converted to WPF DIPs with
    /// that window's DPI — the same convention the dock layout uses for <c>Window.Left/Top</c>.
    /// </summary>
    public static bool TryGetMonitorWorkAreaDip(nint hwnd, out double left, out double top, out double right, out double bottom)
    {
        left = top = right = bottom = 0;
        if (hwnd == 0) return false;

        nint hMon = Win32Native.MonitorFromWindow(hwnd, Win32Native.MonitorDefaultToNearest);
        var info = new Win32Native.MonitorInfo { Size = (uint)Marshal.SizeOf<Win32Native.MonitorInfo>() };
        if (hMon == 0 || !Win32Native.GetMonitorInfoW(hMon, ref info)) return false;

        double scale = GetWindowDpi(hwnd) / 96.0;
        left = info.Work.Left / scale;
        top = info.Work.Top / scale;
        right = info.Work.Right / scale;
        bottom = info.Work.Bottom / scale;
        return true;
    }

    public static int GetWindowDpi(nint hwnd)
    {
        if (hwnd == 0) return 96;
        uint dpi = Win32Native.GetDpiForWindow(hwnd);
        return dpi == 0 ? 96 : (int)dpi;
    }

    public static void SetNoActivateStyle(nint hwnd, bool noActivate)
    {
        if (hwnd == 0) return;
        nint exStyle = Win32Native.GetWindowLongPtrW(hwnd, Win32Native.GwlExStyle);
        nint updated = noActivate
            ? exStyle | Win32Native.WsExNoActivate
            : exStyle & ~Win32Native.WsExNoActivate;
        if (updated != exStyle)
        {
            _ = Win32Native.SetWindowLongPtrW(hwnd, Win32Native.GwlExStyle, updated);
        }
    }

    public static void SetWindowBoundsNoActivate(nint hwnd, int xPx, int yPx, int widthPx, int heightPx)
    {
        if (hwnd == 0) return;
        _ = Win32Native.SetWindowPos(
            hwnd,
            0,
            xPx,
            yPx,
            widthPx,
            heightPx,
            Win32Native.SwpNoZOrder | Win32Native.SwpNoActivate);
    }

    public static void TrySetForeground(nint hwnd)
    {
        if (hwnd != 0)
        {
            _ = Win32Native.SetForegroundWindow(hwnd);
        }
    }

    public static bool TryGetWindowPixels(nint hwnd, out int left, out int top, out int width, out int height)
    {
        bool ok = Win32Native.GetWindowRect(hwnd, out Win32Native.Rect rect);
        left = rect.Left;
        top = rect.Top;
        width = rect.Right - left;
        height = rect.Bottom - top;
        return ok && width > 0 && height > 0;
    }

    public static bool PositionShadow(nint shadow, nint card, int left, int top, int width, int height)
        => Win32Native.SetWindowPos(shadow, card, left, top, width, height,
            Win32Native.SwpNoActivate | Win32Native.SwpShowWindow);

    public static void HideShadow(nint shadow)
        => _ = Win32Native.SetWindowPos(shadow, 0, 0, 0, 0, 0, Win32Native.SwpNoActivate |
            Win32Native.SwpNoZOrder | Win32Native.SwpNoMove | Win32Native.SwpNoSize | Win32Native.SwpHideWindow);

    /// <summary>
    /// Reliably promotes a tool or popup window to foreground even when invoked asynchronously from a low-level hook.
    /// </summary>
    public static bool ForceActivateWindow(nint hwnd)
    {
        if (hwnd == 0) return false;

        nint fg = Win32Native.GetForegroundWindow();
        if (fg == hwnd)
        {
            _ = Win32Native.BringWindowToTop(hwnd);
            _ = Win32Native.SetActiveWindow(hwnd);
            return true;
        }

        uint fgTid = fg != 0 ? Win32Native.GetWindowThreadProcessId(fg, out _) : 0;
        uint curTid = Win32Native.GetCurrentThreadId();
        bool attached = false;

        if (fgTid != 0 && fgTid != curTid)
        {
            attached = Win32Native.AttachThreadInput(fgTid, curTid, true);
        }

        try
        {
            _ = Win32Native.BringWindowToTop(hwnd);
            _ = Win32Native.SetForegroundWindow(hwnd);
            _ = Win32Native.SetActiveWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                _ = Win32Native.AttachThreadInput(fgTid, curTid, false);
            }
        }

        if (Win32Native.GetForegroundWindow() != hwnd)
        {
            Win32Native.SwitchToThisWindow(hwnd, true);
            _ = Win32Native.SetForegroundWindow(hwnd);
        }

        return Win32Native.GetForegroundWindow() == hwnd;
    }

    public static (double LeftDip, double TopDip, double WidthDip, double HeightDip)? GetWindowBoundsDip(nint hwnd)
    {
        if (hwnd == 0) return null;

        Win32Native.Rect bounds;
        if (Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DwmwaExtendedFrameBounds, out bounds, Marshal.SizeOf<Win32Native.Rect>()) != 0)
        {
            if (!Win32Native.GetWindowRect(hwnd, out bounds))
            {
                return null;
            }
        }

        double scale = Math.Max(96, GetWindowDpi(hwnd)) / 96.0;
        return (
            bounds.Left / scale,
            bounds.Top / scale,
            Math.Max(0, bounds.Right - bounds.Left) / scale,
            Math.Max(0, bounds.Bottom - bounds.Top) / scale);
    }

    public static (double XDip, double YDip) ScreenPixelsToDip(int xPx, int yPx, nint referenceHwnd)
    {
        double scale = Math.Max(96, GetWindowDpi(referenceHwnd)) / 96.0;
        return (xPx / scale, yPx / scale);
    }
}
