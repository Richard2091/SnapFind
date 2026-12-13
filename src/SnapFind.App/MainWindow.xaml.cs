using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Platform.Win32;

namespace SnapFind.App;

public partial class MainWindow : Window, IDisposable
{
    private readonly LauncherViewModel _vm;
    private readonly ThemeManager _themeManager;
    private readonly GlobalHotKeyHost _hotKeyHost = new();
    private HwndSource? _hwndSource;
    private nint _hwnd;
    private bool _allowClose;

    public MainWindow(LauncherViewModel viewModel, ThemeManager themeManager)
    {
        InitializeComponent();
        _vm = viewModel;
        _themeManager = themeManager;
        DataContext = _vm;

        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.RequestHide += HideLauncher;
        _themeManager.ThemeChanged += OnThemeChanged;
        _hotKeyHost.HotKeyPressed += ToggleLauncher;
    }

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

        DwmBackdropHelper.ApplyBackdrop(_hwnd, _themeManager.BackdropKind, _themeManager.IsDarkMode);
        _hotKeyHost.Register(_hwnd);
        _vm.HotKeyHint = _hotKeyHost.ActiveHotKeyLabel;

        CenterOnPrimaryUpperThird();
        _vm.RefreshInitialHotItems();
        SearchBox.Focus();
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
        _hotKeyHost.Dispose();
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        GC.SuppressFinalize(this);
    }

    private void OnThemeChanged(bool isDarkMode, SnapFindBackdropKind backdropKind)
    {
        if (_hwnd != 0)
        {
            DwmBackdropHelper.ApplyBackdrop(_hwnd, backdropKind, isDarkMode);
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        DwmBackdropHelper.HandleSizeMoveMessage(hwnd, msg, _themeManager.BackdropKind, _themeManager.IsDarkMode);
        if (SystemThemeDetector.IsSystemThemeChangeMessage(msg, lParam))
        {
            _themeManager.HandleSystemThemeBroadcast();
        }

        if (_hotKeyHost.ProcessWindowMessage(msg, wParam))
        {
            handled = true;
        }

        return 0;
    }

    private void ToggleLauncher()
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

    public void ShowLauncher(string? prefillQuery = null)
    {
        if (prefillQuery is not null)
        {
            _vm.QueryText = prefillQuery;
        }

        CenterOnPrimaryUpperThird();
        Opacity = 0;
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

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private void HideLauncher()
    {
        Hide();
    }

    private void CenterOnPrimaryUpperThird()
    {
        Rect workArea = SystemParameters.WorkArea;
        Left = workArea.Left + (workArea.Width - Width) / 2.0;
        Top = workArea.Top + Math.Max(72, workArea.Height * 0.20);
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
        if (e.Key == Key.Enter)
        {
            bool reveal = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            _ = _vm.ExecuteSelectedAsync(reveal);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            HideLauncher();
            e.Handled = true;
        }
    }

    private void OnResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _ = _vm.ExecuteSelectedAsync();
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement fe && fe is not System.Windows.Controls.TextBox)
        {
            DragMove();
        }
    }

    private void OnRetryElevationClick(object sender, RoutedEventArgs e)
    {
        _vm.RetryLaunchElevatedService();
    }
}
