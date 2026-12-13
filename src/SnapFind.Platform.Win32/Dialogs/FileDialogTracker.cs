using System.Runtime.InteropServices;
using SnapFind.Platform.Win32.Threading;

namespace SnapFind.Platform.Win32.Dialogs;

public sealed record FileDialogInfo(
    nint Hwnd,
    DockLayoutResult DockBounds,
    bool IsElevated);

/// <summary>
/// Zero-polling event-driven #32770 file dialog tracker via SetWinEventHook + 50 ms debounce on STA worker.
/// </summary>
public sealed class FileDialogTracker : IDisposable
{
    private readonly StaWorkerQueue _staWorker;
    private readonly HashSet<nint> _ownedHwnds = [];
    private readonly Lock _debounceLock = new();
    private readonly List<nint> _hookHandles = [];
    private Win32Native.WinEventDelegate? _winEventDelegate;
    private Timer? _debounceTimer;
    private FileDialogInfo? _currentDialog;
    private nint _pendingEventHwnd;
    private bool _disposed;

    public FileDialogTracker(StaWorkerQueue staWorker)
    {
        _staWorker = staWorker;
    }

    public FileDialogInfo? CurrentDialog => _currentDialog;

    public event Action<FileDialogInfo?>? ActiveDialogChanged;
    public event Action<FileDialogInfo>? DialogBoundsChanged;

    public void RegisterOwnedWindow(nint hwnd)
    {
        if (hwnd != 0)
        {
            lock (_debounceLock)
            {
                _ownedHwnds.Add(hwnd);
            }
        }
    }

    public void Start()
    {
        if (_hookHandles.Count > 0) return;

        _winEventDelegate = OnWinEvent;
        _ = _staWorker.InvokeAsync(() =>
        {
            uint[] events =
            [
                Win32Native.EventSystemForeground,
                Win32Native.EventObjectCreate,
                Win32Native.EventObjectDestroy,
                Win32Native.EventObjectLocationChange
            ];

            foreach (uint evt in events)
            {
                nint hook = Win32Native.SetWinEventHook(
                    evt,
                    evt,
                    0,
                    _winEventDelegate!,
                    0,
                    0,
                    Win32Native.WineventOutOfContext);
                if (hook != 0)
                {
                    _hookHandles.Add(hook);
                }
            }
        }, TimeSpan.FromSeconds(1), "FileDialogTracker.Start");
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || idObject != 0 || hwnd == 0) return;

        if (eventType == Win32Native.EventObjectLocationChange)
        {
            FileDialogInfo? cur = _currentDialog;
            if (cur is null || cur.Hwnd != hwnd)
            {
                return;
            }
        }

        lock (_debounceLock)
        {
            if (_ownedHwnds.Contains(hwnd) && eventType == Win32Native.EventSystemForeground)
            {
                // Keep sidebar visible when user clicks into the sidebar's own search box!
                return;
            }

            _pendingEventHwnd = hwnd;
            _debounceTimer ??= new Timer(_ => _ = EvaluateForegroundAsync(), null, Timeout.Infinite, Timeout.Infinite);
            _debounceTimer.Change(50, Timeout.Infinite);
        }
    }

    private async Task EvaluateForegroundAsync()
    {
        if (_disposed) return;

        try
        {
            FileDialogInfo? evaluated = await _staWorker.InvokeAsync(
                EvaluateForegroundSta,
                StaWorkerQueue.DefaultTimeout,
                "FileDialogTracker.Evaluate").ConfigureAwait(false);

            FileDialogInfo? prev = _currentDialog;
            if (evaluated is null)
            {
                if (prev is not null)
                {
                    _currentDialog = null;
                    ActiveDialogChanged?.Invoke(null);
                }

                return;
            }

            _currentDialog = evaluated;
            if (prev is null || prev.Hwnd != evaluated.Hwnd)
            {
                ActiveDialogChanged?.Invoke(evaluated);
            }
            else if (prev.DockBounds != evaluated.DockBounds)
            {
                DialogBoundsChanged?.Invoke(evaluated);
            }
        }
        catch
        {
            // Timed out safely; do not hang target window.
        }
    }

    private FileDialogInfo? EvaluateForegroundSta()
    {
        nint fgHwnd = Win32Native.GetForegroundWindow();
        if (fgHwnd == 0) return null;

        lock (_debounceLock)
        {
            if (_ownedHwnds.Contains(fgHwnd))
            {
                // User focused the SnapFind Quick Switch sidebar itself; keep current dialog alive if still valid.
                if (_currentDialog is { } existing && Win32Native.IsWindow(existing.Hwnd) && Win32Native.IsWindowVisible(existing.Hwnd))
                {
                    return InspectDialogBounds(existing.Hwnd, existing.IsElevated);
                }

                return null;
            }
        }

        if (!IsFileDialogWindow(fgHwnd))
        {
            return null;
        }

        bool elevated = Win32Native.IsProcessElevated(fgHwnd);
        return InspectDialogBounds(fgHwnd, elevated);
    }

    public static bool IsFileDialogWindow(nint hwnd)
    {
        if (hwnd == 0 || !Win32Native.IsWindowVisible(hwnd) || Win32Native.IsIconic(hwnd))
        {
            return false;
        }

        string cls = Win32Native.GetWindowClassName(hwnd);
        if (!string.Equals(cls, "#32770", StringComparison.Ordinal))
        {
            return false;
        }

        bool hasModernShellView = false;
        bool hasClassicCombo = false;
        bool hasClassicList = false;
        bool hasTabControl = false;

        Win32Native.EnumChildWindows(hwnd, (child, _) =>
        {
            string childClass = Win32Native.GetWindowClassName(child);
            if (string.Equals(childClass, "SHELLDLL_DefView", StringComparison.Ordinal) ||
                string.Equals(childClass, "DirectUIHWND", StringComparison.Ordinal))
            {
                hasModernShellView = true;
            }
            else if (string.Equals(childClass, "ComboBoxEx32", StringComparison.Ordinal))
            {
                hasClassicCombo = true;
            }
            else if (string.Equals(childClass, "SysListView32", StringComparison.Ordinal))
            {
                hasClassicList = true;
            }
            else if (string.Equals(childClass, "SysTabControl32", StringComparison.Ordinal))
            {
                hasTabControl = true;
            }

            return true;
        }, 0);

        // Exclude property sheets (#32770 with SysTabControl32 and no shell file view).
        if (hasTabControl && !hasModernShellView)
        {
            return false;
        }

        return hasModernShellView || (hasClassicCombo && hasClassicList);
    }

    private static FileDialogInfo? InspectDialogBounds(nint hwnd, bool isElevated)
    {
        Win32Native.Rect bounds;
        if (Win32Native.DwmGetWindowAttribute(hwnd, Win32Native.DwmwaExtendedFrameBounds, out bounds, Marshal.SizeOf<Win32Native.Rect>()) != 0)
        {
            if (!Win32Native.GetWindowRect(hwnd, out bounds))
            {
                return null;
            }
        }

        nint hMon = Win32Native.MonitorFromWindow(hwnd, Win32Native.MonitorDefaultToNearest);
        var monInfo = new Win32Native.MonitorInfo { Size = (uint)Marshal.SizeOf<Win32Native.MonitorInfo>() };
        if (!Win32Native.GetMonitorInfoW(hMon, ref monInfo))
        {
            return null;
        }

        int dpi = DwmBackdropHelper.GetWindowDpi(hwnd);
        DockLayoutResult dock = DockLayoutCalculator.ComputeSidebarRect(
            new RectInt(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom),
            new RectInt(monInfo.Work.Left, monInfo.Work.Top, monInfo.Work.Right, monInfo.Work.Bottom),
            dpi);

        return new FileDialogInfo(hwnd, dock, isElevated);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer?.Dispose();

        nint[] handles = [.. _hookHandles];
        _hookHandles.Clear();

        if (handles.Length > 0)
        {
            try
            {
                _ = _staWorker.InvokeAsync(() =>
                {
                    foreach (nint h in handles)
                    {
                        _ = Win32Native.UnhookWinEvent(h);
                    }
                }, TimeSpan.FromMilliseconds(250), "FileDialogTracker.Unhook");
            }
            catch
            {
                // Ignore during shutdown.
            }
        }
    }
}
