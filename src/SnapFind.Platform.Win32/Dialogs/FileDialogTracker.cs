using System.Runtime.InteropServices;
using SnapFind.Platform.Win32.Threading;

namespace SnapFind.Platform.Win32.Dialogs;

public enum FileDialogKind
{
    OpenFile = 0,
    SaveFile = 1,
    PickFolder = 2
}

public sealed record FileDialogInfo(
    nint Hwnd,
    DockLayoutResult DockBounds,
    bool IsElevated,
    FileDialogKind Kind = FileDialogKind.OpenFile);

/// <summary>
/// Event-driven #32770 file dialog tracker using SetWinEventHook (WINEVENT_OUTOFCONTEXT)
/// pumped on a dedicated Win32 message-loop thread for instant (&lt; 20 ms) detection.
/// </summary>
public sealed class FileDialogTracker : IDisposable
{
    private const int LocationThrottleMs = 16;
    private const int PendingDialogRetryMs = 35;

    private readonly HashSet<nint> _ownedHwnds = [];
    private readonly Lock _stateLock = new();
    private readonly List<nint> _hookHandles = [];
    private Win32Native.WinEventDelegate? _winEventDelegate;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private Timer? _retryTimer;
    private FileDialogInfo? _currentDialog;
    private long _lastLocationTickMs;
    private volatile bool _disposed;
    private double _sidebarWidthDip = DockLayoutCalculator.DefaultSidebarWidth;

    public FileDialogTracker(StaWorkerQueue? _ = null)
    {
    }

    public FileDialogInfo? CurrentDialog
    {
        get
        {
            lock (_stateLock)
            {
                return _currentDialog;
            }
        }
    }

    /// <summary>Card width used for docking (user-resizable, remembered); clamped to the allowed range.</summary>
    public double SidebarWidthDip
    {
        get => Volatile.Read(ref _sidebarWidthDip);
        set => Volatile.Write(ref _sidebarWidthDip, DockLayoutCalculator.ClampSidebarWidth(value));
    }

    public event Action<FileDialogInfo?>? ActiveDialogChanged;
    public event Action<FileDialogInfo>? DialogBoundsChanged;

    public void RegisterOwnedWindow(nint hwnd)
    {
        if (hwnd != 0)
        {
            lock (_stateLock)
            {
                _ownedHwnds.Add(hwnd);
            }
        }
    }

    public static bool ShouldReactToWinEvent(
        uint eventType,
        nint eventHwnd,
        nint currentDialogHwnd,
        bool isOwnedWindow,
        bool isEventClassDialog)
    {
        return eventType switch
        {
            Win32Native.EventSystemForeground => !isOwnedWindow,
            Win32Native.EventObjectDestroy => currentDialogHwnd != 0 && eventHwnd == currentDialogHwnd,
            Win32Native.EventObjectLocationChange => currentDialogHwnd != 0 && eventHwnd == currentDialogHwnd,
            Win32Native.EventObjectShow => isEventClassDialog || (currentDialogHwnd != 0 && eventHwnd == currentDialogHwnd),
            _ => false
        };
    }

    public void Start()
    {
        if (_disposed || _hookThread is not null) return;

        _hookThread = new Thread(RunMessageLoop)
        {
            Name = "SnapFind.WinEventHook",
            IsBackground = true
        };
        _hookThread.Start();
    }

    private void RunMessageLoop()
    {
        _hookThreadId = Win32Native.GetCurrentThreadId();
        if (_disposed)
        {
            return;
        }

        _winEventDelegate = OnWinEvent;
        uint[] events =
        [
            Win32Native.EventSystemForeground,
            Win32Native.EventObjectShow,
            Win32Native.EventObjectDestroy,
            Win32Native.EventObjectLocationChange
        ];

        foreach (uint evt in events)
        {
            nint hook = Win32Native.SetWinEventHook(
                evt,
                evt,
                0,
                _winEventDelegate,
                0,
                0,
                Win32Native.WineventOutOfContext);
            if (hook != 0)
            {
                _hookHandles.Add(hook);
            }
        }

        // Probe immediately in case a #32770 file dialog is already in the foreground at startup.
        EvaluateForegroundNow();

        while (!_disposed && Win32Native.GetMessageW(out Win32Native.Msg msg, 0, 0, 0) > 0)
        {
            _ = Win32Native.TranslateMessage(in msg);
            _ = Win32Native.DispatchMessageW(in msg);
        }

        foreach (nint hook in _hookHandles)
        {
            _ = Win32Native.UnhookWinEvent(hook);
        }

        _hookHandles.Clear();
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
        if (_disposed || idObject != 0 || hwnd == 0)
        {
            return;
        }

        nint currentDialogHwnd;
        bool isOwnedWindow;
        lock (_stateLock)
        {
            currentDialogHwnd = _currentDialog?.Hwnd ?? 0;
            isOwnedWindow = _ownedHwnds.Contains(hwnd);
        }

        bool isEventClassDialog = eventType == Win32Native.EventObjectShow &&
                                  string.Equals(Win32Native.GetWindowClassName(hwnd), "#32770", StringComparison.Ordinal);

        if (!ShouldReactToWinEvent(eventType, hwnd, currentDialogHwnd, isOwnedWindow, isEventClassDialog))
        {
            return;
        }

        if (eventType == Win32Native.EventObjectLocationChange)
        {
            HandleLocationChange(hwnd);
            return;
        }

        EvaluateForegroundNow();
    }

    private void HandleLocationChange(nint hwnd)
    {
        long now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastLocationTickMs) < LocationThrottleMs)
        {
            return;
        }

        Volatile.Write(ref _lastLocationTickMs, now);

        FileDialogInfo? cur;
        lock (_stateLock)
        {
            cur = _currentDialog;
        }

        if (cur is null || cur.Hwnd != hwnd)
        {
            return;
        }

        FileDialogInfo? updated = InspectDialogBounds(cur.Hwnd, cur.IsElevated);
        if (updated is null)
        {
            return;
        }

        bool changed = false;
        lock (_stateLock)
        {
            if (_currentDialog is { } latest && latest.Hwnd == updated.Hwnd && latest.DockBounds != updated.DockBounds)
            {
                _currentDialog = updated;
                changed = true;
            }
        }

        if (changed)
        {
            ThreadPool.QueueUserWorkItem(static state =>
            {
                (FileDialogTracker tracker, FileDialogInfo info) = ((FileDialogTracker, FileDialogInfo))state!;
                if (!tracker._disposed)
                {
                    tracker.DialogBoundsChanged?.Invoke(info);
                }
            }, (this, updated));
        }
    }

    private void EvaluateForegroundNow()
    {
        if (_disposed) return;

        nint fgHwnd = Win32Native.GetForegroundWindow();
        FileDialogInfo? evaluated = EvaluateWindowInfo(fgHwnd, out bool pendingDialogNotReady);

        if (pendingDialogNotReady)
        {
            SchedulePendingDialogRetry();
        }

        FileDialogInfo? notifyActive = null;
        bool shouldNotifyActive = false;
        FileDialogInfo? notifyBounds = null;

        lock (_stateLock)
        {
            FileDialogInfo? prev = _currentDialog;
            if (evaluated is null)
            {
                if (prev is not null)
                {
                    _currentDialog = null;
                    notifyActive = null;
                    shouldNotifyActive = true;
                }
            }
            else
            {
                _currentDialog = evaluated;
                if (prev is null || prev.Hwnd != evaluated.Hwnd)
                {
                    notifyActive = evaluated;
                    shouldNotifyActive = true;
                }
                else if (prev.DockBounds != evaluated.DockBounds)
                {
                    notifyBounds = evaluated;
                }
            }
        }

        if (shouldNotifyActive)
        {
            ThreadPool.QueueUserWorkItem(static state =>
            {
                (FileDialogTracker tracker, FileDialogInfo? info) = ((FileDialogTracker, FileDialogInfo?))state!;
                if (!tracker._disposed)
                {
                    tracker.ActiveDialogChanged?.Invoke(info);
                }
            }, (this, notifyActive));
        }
        else if (notifyBounds is not null)
        {
            ThreadPool.QueueUserWorkItem(static state =>
            {
                (FileDialogTracker tracker, FileDialogInfo info) = ((FileDialogTracker, FileDialogInfo))state!;
                if (!tracker._disposed)
                {
                    tracker.DialogBoundsChanged?.Invoke(info);
                }
            }, (this, notifyBounds));
        }
    }

    private FileDialogInfo? EvaluateWindowInfo(nint fgHwnd, out bool pendingDialogNotReady)
    {
        pendingDialogNotReady = false;
        if (fgHwnd == 0) return null;

        lock (_stateLock)
        {
            if (_ownedHwnds.Contains(fgHwnd))
            {
                if (_currentDialog is { } existing && Win32Native.IsWindow(existing.Hwnd) && Win32Native.IsWindowVisible(existing.Hwnd))
                {
                    return InspectDialogBounds(existing.Hwnd, existing.IsElevated);
                }

                return null;
            }
        }

        if (!IsFileDialogWindow(fgHwnd))
        {
            // A #32770 window may receive foreground briefly before its DirectUIHWND / SHELLDLL_DefView child is ready.
            if (Win32Native.IsWindowVisible(fgHwnd) &&
                string.Equals(Win32Native.GetWindowClassName(fgHwnd), "#32770", StringComparison.Ordinal))
            {
                pendingDialogNotReady = true;
            }

            return null;
        }

        bool elevated = Win32Native.IsProcessElevated(fgHwnd);
        return InspectDialogBounds(fgHwnd, elevated);
    }

    private void SchedulePendingDialogRetry()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _retryTimer ??= new Timer(_ => EvaluateForegroundNow(), null, Timeout.Infinite, Timeout.Infinite);
            _retryTimer.Change(PendingDialogRetryMs, Timeout.Infinite);
        }
    }

    public static FileDialogKind ClassifyDialogKind(string? windowTitle, string? okButtonText)
    {
        if (ContainsAny(okButtonText, "保存", "另存为", "Save", "Export", "导出"))
        {
            return FileDialogKind.SaveFile;
        }

        if (ContainsAny(okButtonText, "选择文件夹", "Select Folder", "选择目录", "Choose Folder", "浏览文件夹"))
        {
            return FileDialogKind.PickFolder;
        }

        if (ContainsAny(windowTitle, "保存", "另存为", "Save", "Export", "导出"))
        {
            return FileDialogKind.SaveFile;
        }

        if (ContainsAny(windowTitle, "选择文件夹", "Select Folder", "选择目录", "Choose Folder", "浏览文件夹"))
        {
            return FileDialogKind.PickFolder;
        }

        return FileDialogKind.OpenFile;
    }

    private static bool ContainsAny(string? source, params string[] needles)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        foreach (string needle in needles)
        {
            if (source.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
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

    private FileDialogInfo? InspectDialogBounds(nint hwnd, bool isElevated)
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
            dpi,
            SidebarWidthDip);

        string title = Win32Native.GetWindowTextTimeout(hwnd, 40);
        nint okBtn = Win32Native.GetDlgItem(hwnd, 1);
        string okText = okBtn != 0 ? Win32Native.GetWindowTextTimeout(okBtn, 40) : string.Empty;
        FileDialogKind kind = ClassifyDialogKind(title, okText);

        return new FileDialogInfo(hwnd, dock, isElevated, kind);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_stateLock)
        {
            _retryTimer?.Dispose();
            _retryTimer = null;
        }

        if (_hookThreadId != 0)
        {
            _ = Win32Native.PostThreadMessageW(_hookThreadId, Win32Native.WmQuit, 0, 0);
        }

        _hookThread?.Join(TimeSpan.FromMilliseconds(300));
        _hookThread = null;
    }
}
