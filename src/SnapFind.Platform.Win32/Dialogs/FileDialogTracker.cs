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
/// Only foreground / show events are hooked system-wide; destroy, hide and location events are
/// hooked on the active dialog's thread alone, and only while a file dialog is active.
/// </summary>
public sealed class FileDialogTracker : IDisposable
{
    private const int LocationThrottleMs = 16;
    private const int PendingDialogRetryMs = 35;

    // A #32770 can take the foreground before its shell view children exist. Re-check it for about
    // one second, then give up so a focused message box or task dialog is not polled indefinitely.
    private const int PendingDialogMaxRetries = 28;

    // Posted to the hook thread so that every evaluation (and every hook change) runs on that thread.
    private const uint WmReevaluate = (uint)Win32Native.WmApp + 0x51;

    // File-name box of a classic Explorer-style GetOpenFileName dialog (cmb13 / edt1).
    internal const int FileNameComboId = 1148;
    internal const int FileNameEditId = 1152;

    private static readonly uint[] GlobalEvents =
    [
        Win32Native.EventSystemForeground,
        Win32Native.EventObjectShow
    ];

    private static readonly uint[] DialogScopedEvents =
    [
        Win32Native.EventObjectDestroy,
        Win32Native.EventObjectHide,
        Win32Native.EventObjectLocationChange
    ];

    private readonly HashSet<nint> _ownedHwnds = [];
    private readonly Lock _stateLock = new();
    private readonly Lock _notifyLock = new();
    private HookSession? _session;
    private Timer? _retryTimer;
    private FileDialogInfo? _currentDialog;
    private nint _pendingRetryHwnd;
    private int _pendingRetryCount;
    private long _lastLocationTickMs;
    private Task _notifyTail = Task.CompletedTask;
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
        bool isCurrentDialog = currentDialogHwnd != 0 && eventHwnd == currentDialogHwnd;
        return eventType switch
        {
            Win32Native.EventSystemForeground => !isOwnedWindow,
            Win32Native.EventObjectDestroy => isCurrentDialog,
            Win32Native.EventObjectHide => isCurrentDialog,
            Win32Native.EventObjectLocationChange => isCurrentDialog,
            Win32Native.EventObjectShow => isEventClassDialog || isCurrentDialog,
            _ => false
        };
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_disposed || _session is not null) return;

            var session = new HookSession();
            session.Callback = (hook, eventType, hwnd, idObject, idChild, thread, time) =>
                OnWinEvent(session, eventType, hwnd, idObject);
            session.Thread = new Thread(() => RunMessageLoop(session))
            {
                Name = "SnapFind.WinEventHook",
                IsBackground = true
            };

            _session = session;
            session.Thread.Start();
        }
    }

    /// <summary>
    /// Removes every hook and forgets the active dialog. Raises <see cref="ActiveDialogChanged"/> with null
    /// when a dialog was active, so the sidebar and the Ctrl+G target are released. <see cref="Start"/> may follow.
    /// </summary>
    public void Stop()
    {
        if (StopCore())
        {
            Publish(() => ActiveDialogChanged?.Invoke(null));
        }
    }

    private bool StopCore()
    {
        HookSession? session;
        bool hadDialog;
        lock (_stateLock)
        {
            session = _session;
            _session = null;
            _retryTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            hadDialog = _currentDialog is not null;
            _currentDialog = null;
            _pendingRetryHwnd = 0;
            _pendingRetryCount = 0;
        }

        if (session is null)
        {
            return false;
        }

        // Full fence: either we see the thread id and post WM_QUIT, or the thread sees StopRequested.
        Interlocked.Exchange(ref session.StopRequested, 1);
        uint threadId = Volatile.Read(ref session.ThreadId);
        if (threadId != 0)
        {
            _ = Win32Native.PostThreadMessageW(threadId, Win32Native.WmQuit, 0, 0);
        }

        if (Thread.CurrentThread != session.Thread)
        {
            session.Thread?.Join(TimeSpan.FromMilliseconds(300));
        }

        return hadDialog;
    }

    private void RunMessageLoop(HookSession session)
    {
        foreach (uint evt in GlobalEvents)
        {
            nint hook = Win32Native.SetWinEventHook(evt, evt, 0, session.Callback!, 0, 0, Win32Native.WineventOutOfContext);
            if (hook != 0)
            {
                session.GlobalHooks.Add(hook);
            }
        }

        // SetWinEventHook made this a GUI thread with a message queue, so WM_QUIT can be posted from here on.
        Interlocked.Exchange(ref session.ThreadId, Win32Native.GetCurrentThreadId());

        if (Volatile.Read(ref session.StopRequested) == 0 && !_disposed)
        {
            // Probe immediately in case a file dialog is already in the foreground at startup.
            EvaluateForegroundNow(session);

            while (Win32Native.GetMessageW(out Win32Native.Msg msg, 0, 0, 0) > 0)
            {
                if (msg.Hwnd == 0 && msg.Message == WmReevaluate)
                {
                    EvaluateForegroundNow(session);
                    continue;
                }

                _ = Win32Native.TranslateMessage(in msg);
                _ = Win32Native.DispatchMessageW(in msg);
            }
        }

        UnhookAll(session.DialogHooks);
        UnhookAll(session.GlobalHooks);
        session.DialogHooksThreadId = 0;
    }

    private void OnWinEvent(HookSession session, uint eventType, nint hwnd, int idObject)
    {
        if (_disposed || idObject != 0 || hwnd == 0 || Volatile.Read(ref session.StopRequested) != 0)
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

        EvaluateForegroundNow(session);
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
            Publish(() => DialogBoundsChanged?.Invoke(updated));
        }
    }

    // Runs on the hook thread only.
    private void EvaluateForegroundNow(HookSession session)
    {
        if (_disposed || Volatile.Read(ref session.StopRequested) != 0) return;

        nint fgHwnd = Win32Native.GetForegroundWindow();
        FileDialogInfo? evaluated = EvaluateWindowInfo(fgHwnd, out bool pendingDialogNotReady);

        if (pendingDialogNotReady)
        {
            SchedulePendingDialogRetry(fgHwnd);
        }

        FileDialogInfo? notifyActive = null;
        bool shouldNotifyActive = false;
        FileDialogInfo? notifyBounds = null;

        lock (_stateLock)
        {
            if (!ReferenceEquals(_session, session))
            {
                return;
            }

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
                _pendingRetryHwnd = 0;
                _pendingRetryCount = 0;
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

        UpdateDialogScopedHooks(session, evaluated?.Hwnd ?? 0);

        if (shouldNotifyActive)
        {
            Publish(() => ActiveDialogChanged?.Invoke(notifyActive));
        }
        else if (notifyBounds is not null)
        {
            Publish(() => DialogBoundsChanged?.Invoke(notifyBounds));
        }
    }

    // Runs on the hook thread only: out-of-context hooks deliver to the thread that installed them.
    private static void UpdateDialogScopedHooks(HookSession session, nint dialogHwnd)
    {
        uint processId = 0;
        uint threadId = dialogHwnd != 0 ? Win32Native.GetWindowThreadProcessId(dialogHwnd, out processId) : 0;
        if (threadId == session.DialogHooksThreadId)
        {
            return;
        }

        UnhookAll(session.DialogHooks);
        session.DialogHooksThreadId = threadId;
        if (threadId == 0)
        {
            return;
        }

        foreach (uint evt in DialogScopedEvents)
        {
            nint hook = Win32Native.SetWinEventHook(evt, evt, 0, session.Callback!, processId, threadId, Win32Native.WineventOutOfContext);
            if (hook != 0)
            {
                session.DialogHooks.Add(hook);
            }
        }
    }

    private static void UnhookAll(List<nint> hooks)
    {
        foreach (nint hook in hooks)
        {
            _ = Win32Native.UnhookWinEvent(hook);
        }

        hooks.Clear();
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
            // A #32770 window often receives foreground before it is visible or its shell view children exist,
            // so detection must not hinge on the later EVENT_OBJECT_SHOW alone. Retries are capped per HWND.
            if (string.Equals(Win32Native.GetWindowClassName(fgHwnd), "#32770", StringComparison.Ordinal))
            {
                pendingDialogNotReady = true;
            }

            return null;
        }

        bool elevated = Win32Native.IsProcessElevated(fgHwnd);
        return InspectDialogBounds(fgHwnd, elevated);
    }

    private void SchedulePendingDialogRetry(nint hwnd)
    {
        lock (_stateLock)
        {
            if (_disposed || _session is null) return;

            if (hwnd != _pendingRetryHwnd)
            {
                _pendingRetryHwnd = hwnd;
                _pendingRetryCount = 0;
            }

            if (_pendingRetryCount >= PendingDialogMaxRetries)
            {
                return;
            }

            _pendingRetryCount++;
            _retryTimer ??= new Timer(_ => PostReevaluate(), null, Timeout.Infinite, Timeout.Infinite);
            _retryTimer.Change(PendingDialogRetryMs, Timeout.Infinite);
        }
    }

    private void PostReevaluate()
    {
        uint threadId;
        lock (_stateLock)
        {
            threadId = _session is { } session ? Volatile.Read(ref session.ThreadId) : 0;
        }

        if (threadId != 0)
        {
            _ = Win32Native.PostThreadMessageW(threadId, WmReevaluate, 0, 0);
        }
    }

    // Handlers run off the hook thread, one at a time and in the order the changes were observed,
    // so a quick show → hide pair can never be delivered as hide → show.
    private void Publish(Action notify)
    {
        lock (_notifyLock)
        {
            _notifyTail = _notifyTail.ContinueWith(
                _ =>
                {
                    if (!_disposed)
                    {
                        notify();
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    public static FileDialogKind ClassifyDialogKind(string? windowTitle, string? okButtonText)
    {
        okButtonText = okButtonText?.Replace("&", string.Empty, StringComparison.Ordinal);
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

    // Classification falls back to OpenFile for unknown dialogs. That is sufficient for
    // navigation, but submitting a filename requires positive identification at click time.
    internal static bool CanConfirmSelection(FileDialogKind kind, string? title, string? okButtonText)
    {
        if (string.IsNullOrWhiteSpace(okButtonText) || kind == FileDialogKind.SaveFile ||
            ClassifyDialogKind(title, okButtonText) != kind)
        {
            return false;
        }

        return kind == FileDialogKind.PickFolder ||
               ContainsAny(okButtonText.Replace("&", string.Empty, StringComparison.Ordinal),
                   "打开", "上传", "导入", "选择文件", "Open", "Upload", "Import", "Select File", "Choose File");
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

        bool hasDuiView = false;
        bool hasShellView = false;
        bool hasTabControl = false;

        Win32Native.EnumChildWindows(hwnd, (child, _) =>
        {
            switch (Win32Native.GetWindowClassName(child))
            {
                case "DUIViewWndClassName":
                    hasDuiView = true;
                    return false; // Conclusive: stop enumerating.
                case "SHELLDLL_DefView":
                    hasShellView = true;
                    break;
                case "SysTabControl32":
                    hasTabControl = true;
                    break;
            }

            return true;
        }, 0);

        bool hasFileNameBox = !hasDuiView && hasShellView && !hasTabControl &&
                              (Win32Native.GetDlgItem(hwnd, FileNameComboId) != 0 ||
                               Win32Native.GetDlgItem(hwnd, FileNameEditId) != 0);

        return MatchesFileDialogLayout(hasDuiView, hasShellView, hasTabControl, hasFileNameBox);
    }

    /// <summary>
    /// Decides from a #32770 window's children whether it is an open / save / pick-folder dialog.
    /// A bare DirectUIHWND is not enough: TaskDialog prompts (#32770 → DirectUIHWND) would match.
    /// </summary>
    public static bool MatchesFileDialogLayout(bool hasDuiView, bool hasShellView, bool hasTabControl, bool hasFileNameBox)
    {
        // Vista+ IFileDialog (open, save and pick-folder) hosts its browser in DUIViewWndClassName.
        if (hasDuiView)
        {
            return true;
        }

        // Property sheets and the print dialog (PrintDlgEx lists printers in a SHELLDLL_DefView) are tabbed.
        if (hasTabControl)
        {
            return false;
        }

        // Classic Explorer-style GetOpenFileName: a shell view plus the file-name box.
        return hasShellView && hasFileNameBox;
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

        _ = StopCore();

        lock (_stateLock)
        {
            _retryTimer?.Dispose();
            _retryTimer = null;
        }
    }

    private sealed class HookSession
    {
        public Thread? Thread;
        public Win32Native.WinEventDelegate? Callback; // Rooted here for the lifetime of the hooks.
        public uint ThreadId;
        public int StopRequested;
        public readonly List<nint> GlobalHooks = [];
        public readonly List<nint> DialogHooks = [];
        public uint DialogHooksThreadId;
    }
}
