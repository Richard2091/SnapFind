namespace SnapFind.Platform.Win32.Hooks;

/// <summary>
/// Strict &lt; 1 ms Win32 focus whitelist preventing Explorer direct-typing from hijacking
/// native search box, address bar, or inline file rename inputs.
/// </summary>
public static class ExplorerFocusGuard
{
    public static bool IsEligibleForegroundClass(string? foregroundClass)
        => foregroundClass is "CabinetWClass" or "Progman" or "WorkerW";

    public static bool IsEligibleFocusControlClass(string? focusedClass)
        => focusedClass is "DirectUIHWND" or "SysListView32";

    public static bool IsDisallowedAncestorClass(string? className)
        => className is "SearchEditBoxWrapperClass"
            or "SearchBox"
            or "Address Band Root"
            or "TravelBand"
            or "Edit"
            or "ComboBox"
            or "SysTreeView32"
            or "ToolbarWindow32";

    public static bool IsEligibleFocus(string? foregroundClass, string? focusedControlClass)
        => IsEligibleForegroundClass(foregroundClass) && IsEligibleFocusControlClass(focusedControlClass);

    public static bool CheckForegroundFocus(out nint foregroundHwnd)
    {
        foregroundHwnd = Win32Native.GetForegroundWindow();
        if (foregroundHwnd == 0)
        {
            return false;
        }

        string fgClass = Win32Native.GetWindowClassName(foregroundHwnd);
        if (!IsEligibleForegroundClass(fgClass))
        {
            return false;
        }

        uint tid = Win32Native.GetWindowThreadProcessId(foregroundHwnd, out _);
        if (tid == 0)
        {
            return false;
        }

        var gui = new Win32Native.GuiThreadInfo
        {
            Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32Native.GuiThreadInfo>()
        };

        if (!Win32Native.GetGUIThreadInfo(tid, ref gui) || gui.HwndFocus == 0)
        {
            return false;
        }

        string focusClass = Win32Native.GetWindowClassName(gui.HwndFocus);
        if (!IsEligibleFocusControlClass(focusClass))
        {
            return false;
        }

        // Guard against nested Win10/11 search box or address bar ancestors.
        nint cur = Win32Native.GetParent(gui.HwndFocus);
        for (int depth = 0; cur != 0 && cur != foregroundHwnd && depth < 5; depth++)
        {
            string parentClass = Win32Native.GetWindowClassName(cur);
            if (IsDisallowedAncestorClass(parentClass))
            {
                return false;
            }

            cur = Win32Native.GetParent(cur);
        }

        return true;
    }
}
