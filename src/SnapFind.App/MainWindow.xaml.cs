using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFind.App.Behaviors;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Settings;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;

namespace SnapFind.App;

public partial class MainWindow : Window, IDisposable, IResizeGripHost
{
    // Window sizes include the transparent shadow margin (SoftShadowDecorator padding 32 left/right in XAML).
    private const double DefaultWidth = 764;
    private const double MinWindowWidth = 620;
    private const double DefaultResultsHeight = 388;
    private const double MinResultsHeight = 160;

    private readonly LauncherViewModel _vm;
    private readonly ThemeManager _themeManager;
    private readonly WindowLayoutStore? _layoutStore;
    private readonly GlobalHotKeyHost _hotKeyHost = new();
    private readonly SystemTrayIconHost _trayHost = new();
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
        _hotKeyHost.HotKeyPressed += ToggleLauncher;
        _trayHost.LeftClick += () => ShowLauncher();
        _trayHost.RightClick += ShowTrayContextMenu;
    }

    public string PreferredHotKeyPreset { get; private set; }
    public event Action? RequestOpenSettings;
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
        SearchBox.Focus();
    }

    public void ApplyHotKeyPreset(string preset)
    {
        PreferredHotKeyPreset = preset;
        if (_hwnd == 0) return;
        _hotKeyHost.Register(_hwnd, preset);
        _vm.HotKeyHint = _hotKeyHost.ActiveHotKeyLabel;
        _trayHost.UpdateTooltip($"SnapFind ({_hotKeyHost.ActiveHotKeyLabel})");
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_allowClose && IsVisible)
        {
            HideLauncher();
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
        if (IsVisible && IsActive)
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
        DwmBackdropHelper.ForceActivateWindow(new WindowInteropHelper(this).Handle);
        Activate();
        SearchBox.Focus();
        if (prefillQuery is not null)
        {
            SearchBox.CaretIndex = SearchBox.Text.Length;
        }
        else
        {
            SearchBox.SelectAll();
        }

        // Re-entering while the exit animation is still running simply reverses it.
        SurfaceAnimator.Enter(LauncherCard, fromScale: wasVisible ? 0.99 : 0.97, offsetY: wasVisible ? -2 : -10);
    }

    private void HideLauncher()
    {
        _vm.CloseActionMenu();
        if (!IsVisible) return;

        SurfaceAnimator.Exit(LauncherCard, Hide);
    }

    /// <summary>Remembered size and position when still on a connected screen; otherwise centered in the upper third.</summary>
    private void PlaceLauncher()
    {
        LauncherLayout layout = _layoutStore?.Current.Launcher ?? new LauncherLayout();
        Rect work = CurrentWorkArea();
        Width = Math.Clamp(layout.Width ?? DefaultWidth, MinWindowWidth, Math.Max(MinWindowWidth, work.Width));
        ResultsList.MaxHeight = Math.Clamp(
            layout.ResultsHeight ?? DefaultResultsHeight,
            MinResultsHeight,
            Math.Max(MinResultsHeight, work.Height * 0.75));

        if (layout.Left is { } left && layout.Top is { } top && IsReachable(left, top, Width))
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
        return virtualScreen.Contains(new Point(left + width / 2.0, top + 50));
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
                Left = includePosition ? Left : l.Launcher.Left,
                Top = includePosition ? Top : l.Launcher.Top,
                Width = Width,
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
    }

    private void OnSearchBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (TryHandleActionShortcuts(e))
        {
            return;
        }

        if (_vm.IsActionMenuOpen)
        {
            if (e.Key == Key.Down)
            {
                _vm.MoveActionSelection(+1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                _vm.MoveActionSelection(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                _ = _vm.ExecuteSelectedActionAsync();
                e.Handled = true;
            }
            else if (e.Key is Key.Escape or Key.Left or Key.Tab)
            {
                _vm.CloseActionMenu();
                e.Handled = true;
            }

            return;
        }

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
            bool reveal = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            _ = _vm.ExecuteSelectedAsync(reveal);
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
        if (TryHandleActionShortcuts(e))
        {
            return;
        }

        if (e.Key is Key.Tab or Key.Right && _vm.SelectedItem is not null && !_vm.IsActionMenuOpen)
        {
            _vm.OpenActionMenu();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (_vm.IsActionMenuOpen)
            {
                _ = _vm.ExecuteSelectedActionAsync();
            }
            else
            {
                bool reveal = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
                _ = _vm.ExecuteSelectedAsync(reveal);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_vm.IsActionMenuOpen)
            {
                _vm.CloseActionMenu();
            }
            else
            {
                HideLauncher();
            }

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

    private void OnActionListClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedAction is not null)
        {
            _ = _vm.ExecuteSelectedActionAsync();
            SearchBox.Focus();
        }
    }

    private void OnActionsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = _vm.ExecuteSelectedActionAsync();
            SearchBox.Focus();
            e.Handled = true;
        }
        else if (e.Key is Key.Escape or Key.Left or Key.Tab)
        {
            _vm.CloseActionMenu();
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private bool TryHandleActionShortcuts(KeyEventArgs e)
    {
        if (_vm.SelectedItem is null) return false;

        ModifierKeys mods = Keyboard.Modifiers;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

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
