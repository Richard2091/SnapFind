namespace SnapFind.Platform.Win32.Hooks;

/// <summary>只在快捷搜索可见时跟踪前台，鼠标钩子线程只向当前窗口投递按下通知。</summary>
public sealed class LauncherFocusGuard
{
    private sealed record Session(nint Window, int Id);

    private const int WmLauncherPointerDown = Win32Native.WmApp + 0x53;
    private volatile Session? _session;
    private int _nextId;
    private nint _originalForeground;

    public static nint ForegroundWindow
    {
        get
        {
            nint foreground = Win32Native.GetForegroundWindow();
            return foreground != 0 ? foreground : Win32Native.GetActiveWindow();
        }
    }
    public bool IsWatching => _session is not null;

    public void Start(nint launcher, nint originalForeground)
    {
        _originalForeground = originalForeground;
        _session = new Session(launcher, ++_nextId);
    }

    public void Stop() => _session = null;

    public bool ShouldHideForForeground(nint foreground)
    {
        if (_session is not { } session || foreground == 0) return false;

        if (BelongsToLauncher(session.Window, foreground))
        {
            // 一旦真正取得前台，切回唤醒前的窗口也属于失焦。
            _originalForeground = 0;
            return false;
        }

        // 系统可能拒绝激活。原窗口仍在前台时保持可用，再次点击原窗口由按下通知处理。
        return foreground != _originalForeground;
    }

    internal void NotifyPointerDown(Win32Native.PointInt point)
    {
        if (_session is not { } session) return;

        // 与系统鼠标消息相同的有符号屏幕坐标，窗口命中和归属判断都留在界面线程。
        int position = (ushort)point.X | (point.Y << 16);
        _ = Win32Native.PostMessageW(session.Window, WmLauncherPointerDown, (nuint)session.Id, position);
    }

    public bool ShouldHideForMessage(int message, nint wParam, nint lParam)
    {
        if (message != WmLauncherPointerDown || _session is not { } session || wParam != session.Id)
        {
            return false;
        }

        var point = new Win32Native.PointInt { X = (short)lParam, Y = (short)(lParam >> 16) };
        return ShouldHideForPointerTarget(Win32Native.WindowFromPoint(point));
    }

    public bool ShouldHideForPointerTarget(nint target)
        => _session is { } session && !BelongsToLauncher(session.Window, target);

    private static bool BelongsToLauncher(nint launcher, nint window)
    {
        // 子控件、弹层和有所有者的对话框均属于搜索框。同进程的独立窗口仍算外部。
        for (int depth = 0; window != 0 && depth < 32; depth++)
        {
            if (window == launcher) return true;
            nint owner = Win32Native.GetWindow(window, Win32Native.GwOwner);
            window = owner != 0 ? owner : Win32Native.GetParent(window);
        }

        return false;
    }
}
