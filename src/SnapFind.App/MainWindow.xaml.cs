using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFind.App.Behaviors;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Search;
using SnapFind.Core.Settings;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Hooks;

namespace SnapFind.App;

public partial class MainWindow : Window, IDisposable, IResizeGripHost
{
    // 沿用原布局文件的外框坐标，读写时换算为实际卡片尺寸，避免旧版位置偏移或反复缩小。
    private const double LegacyMarginX = 32;
    private const double LegacyMarginTop = 24;
    private const double DefaultWidth = 700;
    private const double MinWindowWidth = 556;
    private const double DefaultResultsHeight = 388;
    private const double MinResultsHeight = 160;

    private readonly LauncherViewModel _vm;
    private readonly ThemeManager _themeManager;
    private readonly WindowLayoutStore? _layoutStore;
    private readonly GlobalHotKeyHost _hotKeyHost = new();
    private readonly SystemTrayIconHost _trayHost = new();
    private readonly DispatcherTimer _foregroundCheck = new(DispatcherPriority.Input)
    {
        Interval = TimeSpan.FromMilliseconds(120)
    };
    private DispatcherOperation? _deactivationCheck;
    private LauncherActionItem? _pressedAction;
    private bool? _trayIconIsDark;
    private HwndSource? _hwndSource;
    private nint _hwnd;
    private bool _allowClose;
    private bool _resizing;
    private double _resizeStartLeft;
    private double _resizeStartWidth;
    private double _resizeStartResultsHeight;
    private double _resizeChromeHeight;

    public MainWindow(
        LauncherViewModel viewModel,
        ThemeManager themeManager,
        string preferredHotKey = "Alt+Space",
        WindowLayoutStore? layoutStore = null)
    {
        InitializeComponent();
        _vm = viewModel;
        _themeManager = themeManager;
        _layoutStore = layoutStore;
        PreferredHotKeyPreset = preferredHotKey;
        DataContext = _vm;

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.RequestHide += HideLauncher;
        _themeManager.ThemeChanged += OnThemeChanged;
        _hotKeyHost.HotKeyPressed += () =>
        {
            if (PreviewRegisteredHotKey is { } preview) preview(_hotKeyHost.ActiveHotKeyLabel);
            else ToggleLauncher();
        };
        _trayHost.LeftClick += () => ShowLauncher();
        _trayHost.RightClick += ShowTrayContextMenu;
        ActionsList.PreviewMouseLeftButtonDown += (_, e) =>
        {
            // 鼠标抬起时的点击次数不可靠，按下时就排除连击和空白区域。
            _pressedAction = e.ClickCount == 1 ? ActionAt(e) : null;
        };
        _foregroundCheck.Tick += (_, _) => CheckLauncherForeground();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) StopWatchingFocus();
        };
    }

    internal LauncherFocusGuard LauncherFocus { get; } = new();
    internal Action<string>? PreviewRegisteredHotKey { get; set; }
    public string PreferredHotKeyPreset { get; private set; }
    public event Action? RequestOpenSettings;
    public event Action<string>? RequestAdvancedSearch;
    public event Action<ThemeColorMode>? RequestChangeColorMode;
    public event Action? RequestReindexFromTray;
    public event Action? RequestExitFromTray;

    public void ForceCloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        _hotKeyHost.Register(_hwnd, PreferredHotKeyPreset);
        _vm.HotKeyHint = _hotKeyHost.ActiveHotKeyLabel;
        _trayHost.Initialize(_hwnd, $"SnapFind ({_hotKeyHost.ActiveHotKeyLabel})");
        ApplyTrayIcon(_themeManager.IsDarkMode);

        PlaceLauncher();
        _vm.RefreshInitialHotItems();
    }

    internal bool TryApplyHotKey(string preset, Action? persist)
    {
        if (!_hotKeyHost.TryReplace(_hwnd, preset, persist)) return false;
        PreferredHotKeyPreset = _hotKeyHost.ActiveHotKeyLabel;
        _vm.HotKeyHint = _hotKeyHost.ActiveHotKeyLabel;
        _trayHost.UpdateTooltip($"SnapFind ({_hotKeyHost.ActiveHotKeyLabel})");
        return true;
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (LauncherFocus.IsWatching && LauncherFocusGuard.ForegroundWindow == _hwnd)
        {
            CheckLauncherForeground();
        }

        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (LauncherFocus.IsWatching && _deactivationCheck is null)
        {
            // 等前台切换完成，避免将自有弹窗或唤醒过程中的短暂失活当成外部切换。
            _deactivationCheck = Dispatcher.InvokeAsync(() =>
            {
                _deactivationCheck = null;
                CheckLauncherForeground();
            }, DispatcherPriority.Input);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideLauncher();
            return;
        }

        Dispose();
        _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm.RequestHide -= HideLauncher;
        base.OnClosing(e);
    }

    public void Dispose()
    {
        StopWatchingFocus();
        _themeManager.ThemeChanged -= OnThemeChanged;
        _trayHost.Dispose();
        _hotKeyHost.Dispose();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        GC.SuppressFinalize(this);
    }

    private void OnThemeChanged(bool isDarkMode, SnapFindBackdropKind backdropKind)
    {
        // Layered rounded floating surface draws directly via DynamicResource brushes.
        ApplyTrayIcon(isDarkMode);
    }

    /// <summary>Tray brand mark follows the resolved Light/Dark appearance (embedded SnapFind[.Light].ico).</summary>
    private void ApplyTrayIcon(bool isDarkMode)
    {
        if (_trayIconIsDark == isDarkMode) return;

        string name = isDarkMode ? "SnapFind.Tray.Dark.ico" : "SnapFind.Tray.Light.ico";
        using System.IO.Stream? stream = typeof(MainWindow).Assembly.GetManifestResourceStream(name);
        if (stream is null) return;

        byte[] ico = new byte[stream.Length];
        stream.ReadExactly(ico);
        if (_trayHost.SetIcon(ico))
        {
            _trayIconIsDark = isDarkMode;
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (LauncherFocus.ShouldHideForMessage(msg, wParam, lParam))
        {
            HideLauncher();
            handled = true;
            return 0;
        }

        if (SystemThemeDetector.IsSystemThemeChangeMessage(msg, lParam))
        {
            _themeManager.HandleSystemThemeBroadcast();
        }

        if (_trayHost.ProcessWindowMessage(msg, lParam))
        {
            handled = true;
            return 0;
        }

        if (_hotKeyHost.ProcessWindowMessage(msg, wParam))
        {
            handled = true;
        }

        return 0;
    }

    public void ToggleLauncher()
    {
        if (PreviewRegisteredHotKey is not null) return;

        if (LauncherFocus.IsWatching && LauncherFocusGuard.ForegroundWindow == _hwnd)
        {
            HideLauncher();
        }
        else
        {
            ShowLauncher();
        }
    }

    private void ShowTrayContextMenu()
    {
        if (_hwnd != 0)
        {
            DwmBackdropHelper.ForceActivateWindow(_hwnd);
        }

        var menu = new ContextMenu();

        var openItem = new MenuItem { Header = "打开 SnapFind" };
        openItem.Click += (_, _) => ShowLauncher();
        menu.Items.Add(openItem);

        var settingsItem = new MenuItem { Header = "偏好设置..." };
        settingsItem.Click += (_, _) => RequestOpenSettings?.Invoke();
        menu.Items.Add(settingsItem);

        var appearanceItem = new MenuItem { Header = "深浅外观" };
        appearanceItem.Items.Add(CreateColorModeMenuItem("跟随系统", ThemeColorMode.System));
        appearanceItem.Items.Add(CreateColorModeMenuItem("浅色模式", ThemeColorMode.Light));
        appearanceItem.Items.Add(CreateColorModeMenuItem("深色模式", ThemeColorMode.Dark));
        menu.Items.Add(appearanceItem);

        var reindexItem = new MenuItem { Header = "重建文件索引" };
        reindexItem.Click += (_, _) => RequestReindexFromTray?.Invoke();
        menu.Items.Add(reindexItem);

        menu.Items.Add(new Separator());

        var exitItem = new MenuItem { Header = "退出 SnapFind" };
        exitItem.Click += (_, _) => RequestExitFromTray?.Invoke();
        menu.Items.Add(exitItem);

        menu.IsOpen = true;
    }

    private MenuItem CreateColorModeMenuItem(string header, ThemeColorMode mode)
    {
        var item = new MenuItem
        {
            Header = header,
            IsChecked = _themeManager.ColorMode == mode
        };
        item.Click += (_, _) => RequestChangeColorMode?.Invoke(mode);
        return item;
    }

    public void InitializeHiddenForTray()
    {
        new WindowInteropHelper(this).EnsureHandle();
    }

    public void ShowLauncher(string? prefillQuery = null)
    {
        if (_allowClose) return;

        StopWatchingFocus();
        nint originalForeground = LauncherFocusGuard.ForegroundWindow;
        _vm.LaunchOriginWindow = originalForeground;
        if (prefillQuery is not null)
        {
            _vm.QueryText = prefillQuery;
        }

        bool wasVisible = IsVisible;
        if (!wasVisible)
        {
            PlaceLauncher();
            SurfaceAnimator.PrepareForShow(LauncherCard);
            ResultsSizer.SnapToContent();
        }

        Show();
        DwmBackdropHelper.ForceActivateWindow(_hwnd);
        Activate();
        Keyboard.Focus(SearchBox);
        if (prefillQuery is not null)
        {
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }
        else
        {
            SearchBox.SelectAll();
        }

        // Re-entering while the exit animation is still running simply reverses it.
        SurfaceAnimator.Enter(LauncherCard, fromScale: wasVisible ? 0.99 : 0.97, offsetY: 0);

        // 未成功激活时 WPF 不会发出 Deactivated，显示期间独立核对系统前台。
        _vm.SetLauncherVisible(true);
        LauncherFocus.Start(_hwnd, originalForeground);
        _foregroundCheck.Start();
        CheckLauncherForeground();
    }

    private void CheckLauncherForeground()
    {
        if (LauncherFocus.ShouldHideForForeground(LauncherFocusGuard.ForegroundWindow))
        {
            HideLauncher();
        }
    }

    private void StopWatchingFocus()
    {
        _pressedAction = null;
        _vm.SetLauncherVisible(false);
        LauncherFocus.Stop();
        _foregroundCheck.Stop();
        _deactivationCheck?.Abort();
        _deactivationCheck = null;
    }

    private void HideLauncher()
    {
        if (!LauncherFocus.IsWatching) return;
        StopWatchingFocus();
        _vm.CloseActionMenu();
        if (!IsVisible) return;

        SurfaceAnimator.Exit(LauncherCard, Hide, offsetY: 0);
    }

    /// <summary>Remembered size and position when still on a connected screen; otherwise centered in the upper third.</summary>
    private void PlaceLauncher()
    {
        LauncherLayout layout = _layoutStore?.Current.Launcher ?? new LauncherLayout();
        Rect work = CurrentWorkArea();
        Width = Math.Clamp(layout.Width - 2 * LegacyMarginX ?? DefaultWidth,
            MinWindowWidth, Math.Max(MinWindowWidth, work.Width));
        ResultsList.MaxHeight = Math.Clamp(
            layout.ResultsHeight ?? DefaultResultsHeight,
            MinResultsHeight,
            Math.Max(MinResultsHeight, work.Height * 0.75));

        if (layout.Left + LegacyMarginX is { } left && layout.Top + LegacyMarginTop is { } top && IsReachable(left, top, Width))
        {
            Left = left;
            Top = top;
            return;
        }

        CenterOnPrimaryUpperThird();
    }

    private void CenterOnPrimaryUpperThird()
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2.0;
        Top = workArea.Top + Math.Max(72, workArea.Height * 0.20);
    }

    /// <summary>The search field (also the drag handle) must land on a screen that is still connected.</summary>
    private static bool IsReachable(double left, double top, double width)
    {
        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        return virtualScreen.Contains(new Point(left + width / 2.0, top + 30));
    }

    private Rect CurrentWorkArea()
        => DwmBackdropHelper.TryGetMonitorWorkAreaDip(_hwnd, out double l, out double t, out double r, out double b)
            ? new Rect(l, t, Math.Max(0, r - l), Math.Max(0, b - t))
            : SystemParameters.WorkArea;

    private void SaveLayout(bool includePosition)
    {
        _layoutStore?.Update(l => l with
        {
            Launcher = l.Launcher with
            {
                Left = includePosition ? Left - LegacyMarginX : l.Launcher.Left,
                Top = includePosition ? Top - LegacyMarginTop : l.Launcher.Top,
                Width = Width + 2 * LegacyMarginX,
                ResultsHeight = ResultsList.MaxHeight
            }
        });
    }

    void IResizeGripHost.BeginGripResize(ResizeEdges edges)
    {
        _resizing = true;
        ResultsSizer.IsSuspended = true;
        _resizeStartLeft = Left;
        _resizeStartWidth = ActualWidth;
        // Start from what is on screen so the edge tracks the cursor even when only a few results are shown.
        _resizeStartResultsHeight = ResultsList.IsVisible ? ResultsList.ActualHeight : ResultsList.MaxHeight;
        _resizeChromeHeight = ActualHeight - (ResultsList.IsVisible ? ResultsList.ActualHeight : 0);
    }

    void IResizeGripHost.UpdateGripResize(ResizeEdges edges, Vector totalDelta)
    {
        if (!_resizing) return;

        Rect work = CurrentWorkArea();
        double maxWidth = Math.Max(MinWindowWidth, work.Width);
        if (edges.HasFlag(ResizeEdges.Left))
        {
            double width = Math.Round(Math.Clamp(_resizeStartWidth - totalDelta.X, MinWindowWidth, maxWidth));
            Left = _resizeStartLeft + (_resizeStartWidth - width);
            Width = width;
        }
        else if (edges.HasFlag(ResizeEdges.Right))
        {
            Width = Math.Round(Math.Clamp(_resizeStartWidth + totalDelta.X, MinWindowWidth, maxWidth));
        }

        if (edges.HasFlag(ResizeEdges.Bottom) && ResultsList.IsVisible)
        {
            // Height = how tall the results list may grow; pin MinHeight while dragging so the edge follows the cursor.
            double maxResults = Math.Max(MinResultsHeight, work.Bottom - Top - _resizeChromeHeight);
            double height = Math.Round(Math.Clamp(_resizeStartResultsHeight + totalDelta.Y, MinResultsHeight, maxResults));
            ResultsList.MinHeight = height;
            ResultsList.MaxHeight = height;
        }
    }

    void IResizeGripHost.EndGripResize(ResizeEdges edges)
    {
        if (!_resizing) return;

        _resizing = false;
        ResultsSizer.IsSuspended = false;
        ResultsList.ClearValue(MinHeightProperty);
        // A position is only pinned once the user has moved the window; until then it stays centered.
        SaveLayout(includePosition: _layoutStore?.Current.Launcher.Left is not null);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LauncherViewModel.SelectedItem) && _vm.SelectedItem is not null)
        {
            ResultsList.ScrollIntoView(_vm.SelectedItem);
        }
        else if (e.PropertyName == nameof(LauncherViewModel.SelectedAction) && _vm.SelectedAction is not null)
        {
            ActionsList.ScrollIntoView(_vm.SelectedAction);
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        // 菜单切换时焦点可能从动作列表回到输入框，长按回车不能跨过确认步骤。
        if (e.IsRepeat && key == Key.Enter)
        {
            e.Handled = true;
            return;
        }

        // 动作抽屉打开时，无论焦点在输入框、结果行或动作行，都由窗口统一处理。
        if (_vm.IsActionMenuOpen)
        {
            if (key is Key.Up or Key.Down)
            {
                _vm.MoveActionSelection(key == Key.Down ? 1 : -1);
                e.Handled = true;
            }
            else if (key is Key.Escape or Key.Left or Key.Tab)
            {
                _vm.CloseActionMenu();
                SearchBox.Focus();
                e.Handled = true;
            }
            else if (key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                _ = _vm.ExecuteSelectedActionAsync();
                if (ActionsList.IsKeyboardFocusWithin) SearchBox.Focus();
                e.Handled = true;
            }
            else if (!_vm.IsProcessActionPending && TryHandleActionShortcuts(e))
            {
                return;
            }
            else if (key == Key.Enter)
            {
                e.Handled = true; // 未匹配的组合键绝不能退回普通回车。
            }
        }

        base.OnPreviewKeyDown(e);
    }

    private void OnSearchBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.IsActionMenuOpen || TryHandleActionShortcuts(e)) return;

        if (e.Key == Key.Tab && _vm.SelectedItem is not null)
        {
            _vm.OpenActionMenu();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Right
            && _vm.SelectedItem is not null
            && SearchBox.SelectionLength == 0
            && SearchBox.CaretIndex == SearchBox.Text.Length)
        {
            _vm.OpenActionMenu();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down)
        {
            _vm.MoveSelection(+1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            _vm.MoveSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers == ModifierKeys.None) _ = _vm.ExecuteSelectedAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                _vm.QueryText = string.Empty;
            }
            else
            {
                HideLauncher();
            }

            e.Handled = true;
        }
    }

    private void OnResultsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.IsActionMenuOpen || TryHandleActionShortcuts(e)) return;

        if (e.Key is Key.Tab or Key.Right && _vm.SelectedItem is not null)
        {
            _vm.OpenActionMenu();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (Keyboard.Modifiers == ModifierKeys.None) _ = _vm.ExecuteSelectedAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            HideLauncher();
            e.Handled = true;
        }
    }

    private void OnResultsMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep)
        {
            var container = ItemsControl.ContainerFromElement(ResultsList, dep) as ListBoxItem;
            if (container?.DataContext is LauncherResultItemVm vm)
            {
                _vm.SelectedItem = vm;
            }
        }

        if (_vm.SelectedItem is not null)
        {
            _vm.OpenActionMenu();
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private LauncherActionItem? ActionAt(MouseButtonEventArgs e)
        => e.OriginalSource is DependencyObject hit
            && ItemsControl.ContainerFromElement(ActionsList, hit) is ListBoxItem item
            ? item.DataContext as LauncherActionItem
            : null;

    private void OnActionListClick(object sender, MouseButtonEventArgs e)
    {
        LauncherActionItem? pressed = _pressedAction;
        _pressedAction = null;
        if (pressed is not null && ReferenceEquals(pressed, _vm.SelectedAction) && ReferenceEquals(pressed, ActionAt(e)))
        {
            e.Handled = true;
            _ = _vm.ExecuteSelectedActionAsync();
            SearchBox.Focus();
        }
    }

    private bool TryHandleActionShortcuts(KeyEventArgs e)
    {
        if (_vm.SelectedItem is null) return false;

        ModifierKeys mods = Keyboard.Modifiers;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Enter && mods == ModifierKeys.Control)
        {
            if (_vm.SelectedItem.IsFileSystemItem && !_vm.SelectedItem.Source.DelegatesExecution)
            {
                _ = _vm.ExecuteActionAsync("reveal");
            }
            e.Handled = true;
            return true;
        }

        if (key == Key.Enter && mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            _ = _vm.ExecuteActionAsync("run_as_admin");
            e.Handled = true;
            return true;
        }

        if (key == Key.Enter && mods == ModifierKeys.Alt)
        {
            _ = _vm.ExecuteActionAsync("properties");
            e.Handled = true;
            return true;
        }

        if (key == Key.C && mods == ModifierKeys.Control && SearchBox.SelectionLength == 0)
        {
            _ = _vm.ExecuteActionAsync("copy_path");
            e.Handled = true;
            return true;
        }

        if (key == Key.T && mods == ModifierKeys.Control)
        {
            _ = _vm.ExecuteActionAsync("open_terminal");
            e.Handled = true;
            return true;
        }

        if (key == Key.D && mods == ModifierKeys.Control)
        {
            _ = _vm.ExecuteActionAsync("toggle_favorite");
            e.Handled = true;
            return true;
        }

        return false;
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.IsProcessActionPending || e.OriginalSource is not DependencyObject hit
            || ItemsControl.ContainerFromElement(ResultsList, hit) is not ListBoxItem)
        {
            return;
        }

        _ = _vm.ExecuteSelectedAsync();
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not FrameworkElement fe || fe is System.Windows.Controls.TextBox)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            // Double-click the header: back to the default size and centered position.
            _layoutStore?.Update(l => l with { Launcher = new LauncherLayout() });
            PlaceLauncher();
            e.Handled = true;
            return;
        }

        double left = Left, top = Top;
        DragMove();
        if (Math.Abs(Left - left) >= 1 || Math.Abs(Top - top) >= 1)
        {
            SaveLayout(includePosition: true);
        }
    }

    private void OnOpenAdvancedSearch(object sender, RoutedEventArgs e)
    {
        HideLauncher();
        RequestAdvancedSearch?.Invoke(_vm.QueryText);
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        HideLauncher();
        RequestOpenSettings?.Invoke();
    }

    private void OnRetryElevationClick(object sender, RoutedEventArgs e)
    {
        _vm.RetryLaunchElevatedService();
    }
}
