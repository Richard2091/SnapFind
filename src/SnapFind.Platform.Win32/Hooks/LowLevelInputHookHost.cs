using System.Threading.Channels;

namespace SnapFind.Platform.Win32.Hooks;

public sealed record BlankSpaceDoubleClickEvent(int ScreenX, int ScreenY, nint ExplorerHwnd, bool IsDesktop);

public enum MiniPopupForwardedKey
{
    Backspace = 0,
    Delete = 1,
    Escape = 2,
    Enter = 3,
    Up = 4,
    Down = 5,
    Tab = 6
}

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
    private readonly DoubleCtrlTracker _doubleCtrl = new();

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
    private readonly Channel<bool> _doubleCtrlChannel = Channel.CreateBounded<bool>(new BoundedChannelOptions(8)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly Channel<MiniPopupForwardedKey> _miniKeyChannel = Channel.CreateBounded<MiniPopupForwardedKey>(new BoundedChannelOptions(32)
    {
        FullMode = BoundedChannelFullMode.DropOldest
    });
    private readonly Channel<char> _miniCharChannel = Channel.CreateBounded<char>(new BoundedChannelOptions(32)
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
    private long _miniSearchHwnd;
    private int _miniSearchVisible;
    private volatile bool _recordingHotKey;
    private bool _disposed;

    public LowLevelInputHookHost(ExplorerBlankHitTester hitTester)
    {
        _hitTester = hitTester;
    }

    public DirectTypeKeyBuffer KeyBuffer => _keyBuffer;
    public LauncherFocusGuard? LauncherFocus { get; init; }
    public bool EnableExplorerDirectTyping { get; set; } = true;
    public bool EnableBlankSpaceDoubleClick { get; set; } = true;
    public bool EnableDoubleCtrlHotKey { get; set; } = true;
    public bool RecordingHotKey { get => _recordingHotKey; set => _recordingHotKey = value; }

    public event Action<nint>? DirectTypeTriggered;
    public event Action<BlankSpaceDoubleClickEvent>? BlankSpaceDoubleClicked;
    public event Action<nint>? QuickSwitchCtrlGPressed;
    public event Action? DoubleCtrlPressed;
    public event Action<MiniPopupForwardedKey>? MiniPopupKeyForwarded;
    public event Action<char>? MiniPopupCharForwarded;

    public void SetActiveFileDialogHwnd(nint hwnd)
    {
        Interlocked.Exchange(ref _activeDialogHwnd, hwnd);
    }

    public void SetMiniSearchState(nint hwnd, bool isVisible)
    {
        Interlocked.Exchange(ref _miniSearchHwnd, hwnd);
        Volatile.Write(ref _miniSearchVisible, isVisible ? 1 : 0);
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
        _ = Task.Run(() => ConsumeDoubleCtrlAsync(_cts.Token));
        _ = Task.Run(() => ConsumeMiniKeysAsync(_cts.Token));
        _ = Task.Run(() => ConsumeMiniCharsAsync(_cts.Token));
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
        if (_recordingHotKey)
        {
            _doubleCtrl.Reset();
            return Win32Native.CallNextHookEx(_kbdHook, nCode, wParam, lParam);
        }

        if (nCode >= 0)
        {
            bool isDown = wParam == Win32Native.WmKeyDown || wParam == Win32Native.WmSysKeyDown;
            bool isUp = wParam == Win32Native.WmKeyUp || wParam == Win32Native.WmSysKeyUp;

            if (isDown || isUp)
            {
                var kb = *(Win32Native.KbdLlHookStruct*)lParam;
                if ((kb.Flags & Win32Native.LlkhfInjected) == 0)
                {
                    if (EnableDoubleCtrlHotKey && _doubleCtrl.OnKeyEvent(kb.VkCode, isDown, kb.Time))
                    {
                        _doubleCtrlChannel.Writer.TryWrite(true);
                    }

                    if (isDown)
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
                        if (EnableExplorerDirectTyping && !ctrl && !alt && !win)
                        {
                            if (_keyBuffer.IsTransitioning)
                            {
                                if (kb.VkCode == Win32Native.VkBack && _keyBuffer.TryBackspaceDuringTransition())
                                {
                                    return 1;
                                }

                                if (kb.VkCode == Win32Native.VkEscape)
                                {
                                    _keyBuffer.CancelTransition();
                                    _miniKeyChannel.Writer.TryWrite(MiniPopupForwardedKey.Escape);
                                    return 1;
                                }

                                if (TryMapAlphanumeric(kb.VkCode, out char queuedChar) &&
                                    _keyBuffer.TryEnqueueDuringTransition(queuedChar))
                                {
                                    return 1;
                                }
                            }

                            // Fallback guard: if mini search popup is visible while Windows still holds focus on Explorer,
                            // swallow Backspace/Delete/Navigation/Chars and forward to mini search so Explorer never navigates back.
                            if (Volatile.Read(ref _miniSearchVisible) != 0)
                            {
                                nint miniHwnd = (nint)Interlocked.Read(ref _miniSearchHwnd);
                                nint fg = Win32Native.GetForegroundWindow();
                                if (fg != 0 && fg != miniHwnd)
                                {
                                    string fgClass = Win32Native.GetWindowClassName(fg);
                                    if (ExplorerFocusGuard.IsEligibleForegroundClass(fgClass))
                                    {
                                        if (TryMapMiniPopupKey(kb.VkCode, out MiniPopupForwardedKey forwarded))
                                        {
                                            _miniKeyChannel.Writer.TryWrite(forwarded);
                                            return 1;
                                        }

                                        if (TryMapAlphanumeric(kb.VkCode, out char extraChar))
                                        {
                                            _miniCharChannel.Writer.TryWrite(extraChar);
                                            return 1;
                                        }
                                    }
                                }
                            }

                            if (TryMapAlphanumeric(kb.VkCode, out char ch) &&
                                ExplorerFocusGuard.CheckForegroundFocus(out nint fgHwnd))
                            {
                                _keyBuffer.StartTransition(ch);
                                _directTypeChannel.Writer.TryWrite(fgHwnd);
                                return 1;
                            }
                        }
                    }
                }
            }
        }

        return Win32Native.CallNextHookEx(_kbdHook, nCode, wParam, lParam);
    }

    private unsafe nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0 && wParam is Win32Native.WmLButtonDown or Win32Native.WmRButtonDown
            or Win32Native.WmMButtonDown or Win32Native.WmXButtonDown)
        {
            LauncherFocus?.NotifyPointerDown(((Win32Native.MsLlHookStruct*)lParam)->Pt);
        }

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

    private static bool TryMapMiniPopupKey(uint vkCode, out MiniPopupForwardedKey key)
    {
        switch (vkCode)
        {
            case Win32Native.VkBack:
                key = MiniPopupForwardedKey.Backspace;
                return true;
            case Win32Native.VkDelete:
                key = MiniPopupForwardedKey.Delete;
                return true;
            case Win32Native.VkEscape:
                key = MiniPopupForwardedKey.Escape;
                return true;
            case Win32Native.VkReturn:
                key = MiniPopupForwardedKey.Enter;
                return true;
            case Win32Native.VkUp:
                key = MiniPopupForwardedKey.Up;
                return true;
            case Win32Native.VkDown:
                key = MiniPopupForwardedKey.Down;
                return true;
            case Win32Native.VkTab:
                key = MiniPopupForwardedKey.Tab;
                return true;
            default:
                key = default;
                return false;
        }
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

    private async Task ConsumeDoubleCtrlAsync(CancellationToken ct)
    {
        await foreach (bool _ in _doubleCtrlChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            DoubleCtrlPressed?.Invoke();
        }
    }

    private async Task ConsumeMiniKeysAsync(CancellationToken ct)
    {
        await foreach (MiniPopupForwardedKey key in _miniKeyChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            MiniPopupKeyForwarded?.Invoke(key);
        }
    }

    private async Task ConsumeMiniCharsAsync(CancellationToken ct)
    {
        await foreach (char ch in _miniCharChannel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        {
            MiniPopupCharForwarded?.Invoke(ch);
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
        _doubleCtrlChannel.Writer.TryComplete();
        _miniKeyChannel.Writer.TryComplete();
        _miniCharChannel.Writer.TryComplete();

        if (_hookThreadId != 0)
        {
            _ = Win32Native.PostThreadMessageW(_hookThreadId, Win32Native.WmQuit, 0, 0);
        }

        _hookThread?.Join(TimeSpan.FromMilliseconds(300));
        _cts.Dispose();
    }
}
