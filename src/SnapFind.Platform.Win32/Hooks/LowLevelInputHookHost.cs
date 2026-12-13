using System.Threading.Channels;

namespace SnapFind.Platform.Win32.Hooks;

public sealed record BlankSpaceDoubleClickEvent(int ScreenX, int ScreenY, nint ExplorerHwnd, bool IsDesktop);

/// <summary>
/// Dedicated native message-loop thread hosting WH_KEYBOARD_LL and WH_MOUSE_LL.
/// Hook callbacks strictly complete in &lt; 1 ms by only writing to bounded Channels.
/// </summary>
public sealed class LowLevelInputHookHost : IDisposable
{
    private readonly record struct BlankCandidate(int X, int Y, nint ForegroundHwnd, bool IsDesktop);

    private readonly ExplorerBlankHitTester _hitTester;
    private readonly DirectTypeKeyBuffer _keyBuffer = new();
    private readonly DoubleClickTracker _doubleClick = new();

    private readonly Channel<nint> _directTypeChannel = Channel.CreateBounded<nint>(new BoundedChannelOptions(32)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly Channel<BlankCandidate> _blankClickChannel = Channel.CreateBounded<BlankCandidate>(new BoundedChannelOptions(16)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly Channel<nint> _ctrlGChannel = Channel.CreateBounded<nint>(new BoundedChannelOptions(8)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });

    private readonly CancellationTokenSource _cts = new();
    private Win32Native.LowLevelHookProc? _kbdProc;
    private Win32Native.LowLevelHookProc? _mouseProc;
    private nint _kbdHook;
    private nint _mouseHook;
    private Thread? _hookThread;
    private uint _hookThreadId;
    private long _activeDialogHwnd;
    private bool _disposed;

    public LowLevelInputHookHost(ExplorerBlankHitTester hitTester)
    {
        _hitTester = hitTester;
    }

    public DirectTypeKeyBuffer KeyBuffer => _keyBuffer;
    public bool EnableExplorerDirectTyping { get; set; } = true;
    public bool EnableBlankSpaceDoubleClick { get; set; } = true;

    public event Action<nint>? DirectTypeTriggered;
    public event Action<BlankSpaceDoubleClickEvent>? BlankSpaceDoubleClicked;
    public event Action<nint>? QuickSwitchCtrlGPressed;

    public void SetActiveFileDialogHwnd(nint hwnd)
    {
        Interlocked.Exchange(ref _activeDialogHwnd, hwnd);
    }

    public void Start()
    {
        if (_hookThread is not null) return;

        _hookThread = new Thread(RunMessageLoop)
        {
            Name = "SnapFind.LLInputHook",
            IsBackground = true
        };
        _hookThread.Start();

        _ = Task.Run(() => ConsumeDirectTypeAsync(_cts.Token));
        _ = Task.Run(() => ConsumeBlankClicksAsync(_cts.Token));
        _ = Task.Run(() => ConsumeCtrlGAsync(_cts.Token));
    }

    private void RunMessageLoop()
    {
        _hookThreadId = Win32Native.GetCurrentThreadId();
        _kbdProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;

        _kbdHook = Win32Native.SetWindowsHookExW(Win32Native.WhKeyboardLl, _kbdProc, 0, 0);
        _mouseHook = Win32Native.SetWindowsHookExW(Win32Native.WhMouseLl, _mouseProc, 0, 0);

        while (Win32Native.GetMessageW(out Win32Native.Msg msg, 0, 0, 0) > 0)
        {
            _ = Win32Native.TranslateMessage(in msg);
            _ = Win32Native.DispatchMessageW(in msg);
        }

        if (_kbdHook != 0)
        {
            _ = Win32Native.UnhookWindowsHookEx(_kbdHook);
            _kbdHook = 0;
        }

        if (_mouseHook != 0)
        {
            _ = Win32Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = 0;
        }
    }

    private unsafe nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && (wParam == Win32Native.WmKeyDown || wParam == Win32Native.WmSysKeyDown))
        {
            var kb = *(Win32Native.KbdLlHookStruct*)lParam;
            if ((kb.Flags & Win32Native.LlkhfInjected) == 0)
            {
                bool ctrl = (Win32Native.GetAsyncKeyState(Win32Native.VkControl) & 0x8000) != 0;
                bool alt = (Win32Native.GetAsyncKeyState(Win32Native.VkMenu) & 0x8000) != 0;
                bool win = (Win32Native.GetAsyncKeyState(Win32Native.VkLWin) & 0x8000) != 0 ||
                           (Win32Native.GetAsyncKeyState(Win32Native.VkRWin) & 0x8000) != 0;

                // Quick Switch Ctrl+G shortcut when a #32770 file dialog is active
                if (ctrl && !alt && !win && kb.VkCode == 'G')
                {
                    nint dlg = (nint)Interlocked.Read(ref _activeDialogHwnd);
                    if (dlg != 0 && Win32Native.GetForegroundWindow() == dlg)
                    {
                        _ctrlGChannel.Writer.TryWrite(dlg);
                        return 1;
                    }
                }

                // Explorer Direct-Typing (< 1 ms fast-path)
                if (EnableExplorerDirectTyping && !ctrl && !alt && !win && TryMapAlphanumeric(kb.VkCode, out char ch))
                {
                    if (_keyBuffer.TryEnqueueDuringTransition(ch))
                    {
                        return 1;
                    }

                    if (ExplorerFocusGuard.CheckForegroundFocus(out nint fgHwnd))
                    {
                        _keyBuffer.StartTransition(ch);
                        _directTypeChannel.Writer.TryWrite(fgHwnd);
                        return 1;
                    }
                }
            }
        }

        return Win32Native.CallNextHookEx(_kbdHook, nCode, wParam, lParam);
    }

    private unsafe nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && EnableBlankSpaceDoubleClick && wParam == Win32Native.WmLButtonDown)
        {
            var ms = *(Win32Native.MsLlHookStruct*)lParam;
            if ((ms.Flags & Win32Native.LlmhfInjected) == 0)
            {
                uint maxTime = Math.Max(150, Win32Native.GetDoubleClickTime());
                int maxDx = Math.Max(2, Win32Native.GetSystemMetrics(Win32Native.SmCxDoubleClk) / 2);
                int maxDy = Math.Max(2, Win32Native.GetSystemMetrics(Win32Native.SmCyDoubleClk) / 2);

                if (_doubleClick.RegisterClick(ms.Pt.X, ms.Pt.Y, ms.Time, maxTime, maxDx, maxDy))
                {
                    nint fg = Win32Native.GetForegroundWindow();
                    string cls = Win32Native.GetWindowClassName(fg);
                    if (ExplorerFocusGuard.IsEligibleForegroundClass(cls))
                    {
                        bool isDesktop = cls is "Progman" or "WorkerW";
                        _blankClickChannel.Writer.TryWrite(new BlankCandidate(ms.Pt.X, ms.Pt.Y, fg, isDesktop));
                    }
                }
            }
        }

        return Win32Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static bool TryMapAlphanumeric(uint vkCode, out char ch)
    {
        if (vkCode is >= 'A' and <= 'Z')
        {
            bool shift = (Win32Native.GetAsyncKeyState(Win32Native.VkShift) & 0x8000) != 0;
            ch = shift ? (char)vkCode : char.ToLowerInvariant((char)vkCode);
            return true;
        }

        if (vkCode is >= '0' and <= '9')
        {
            bool shift = (Win32Native.GetAsyncKeyState(Win32Native.VkShift) & 0x8000) != 0;
            if (!shift)
            {
                ch = (char)vkCode;
                return true;
            }
        }

        ch = default;
        return false;
    }

    private async Task ConsumeDirectTypeAsync(CancellationToken ct)
    {
        await foreach (nint fgHwnd in _directTypeChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            try
            {
                DirectTypeTriggered?.Invoke(fgHwnd);
            }
            catch
            {
                _keyBuffer.CancelTransition();
            }
        }
    }

    private async Task ConsumeBlankClicksAsync(CancellationToken ct)
    {
        await foreach (BlankCandidate candidate in _blankClickChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            if (await _hitTester.IsBlankDoubleClickAsync(candidate.X, candidate.Y, ct).ConfigureAwait(false))
            {
                BlankSpaceDoubleClicked?.Invoke(new BlankSpaceDoubleClickEvent(
                    candidate.X,
                    candidate.Y,
                    candidate.ForegroundHwnd,
                    candidate.IsDesktop));
            }
        }
    }

    private async Task ConsumeCtrlGAsync(CancellationToken ct)
    {
        await foreach (nint dlg in _ctrlGChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            QuickSwitchCtrlGPressed?.Invoke(dlg);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _directTypeChannel.Writer.TryComplete();
        _blankClickChannel.Writer.TryComplete();
        _ctrlGChannel.Writer.TryComplete();

        if (_hookThreadId != 0)
        {
            _ = Win32Native.PostThreadMessageW(_hookThreadId, Win32Native.WmQuit, 0, 0);
        }

        _hookThread?.Join(TimeSpan.FromMilliseconds(300));
        _cts.Dispose();
    }
}
