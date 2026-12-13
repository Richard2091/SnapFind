using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;

namespace SnapFind.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    private readonly ThemeManager _themeManager;
    private nint _hwnd;
    private bool _allowClose;

    public SettingsWindow(SettingsViewModel viewModel, ThemeManager themeManager)
    {
        InitializeComponent();
        _vm = viewModel;
        _themeManager = themeManager;
        DataContext = _vm;
        _themeManager.ThemeChanged += OnThemeChanged;
    }

    public void ForceCloseForExit()
    {
        _allowClose = true;
        Close();
    }

    public void ShowAndActivate()
    {
        _vm.RefreshAll();
        Show();
        if (_hwnd != 0)
        {
            DwmBackdropHelper.ForceActivateWindow(_hwnd);
        }

        Activate();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        DwmBackdropHelper.ApplyBackdrop(_hwnd, _themeManager.BackdropKind, _themeManager.IsDarkMode);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _themeManager.ThemeChanged -= OnThemeChanged;
        base.OnClosing(e);
    }

    private void OnThemeChanged(bool isDarkMode, SnapFindBackdropKind backdropKind)
    {
        if (_hwnd != 0)
        {
            DwmBackdropHelper.ApplyBackdrop(_hwnd, backdropKind, isDarkMode);
        }
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private void OnThemeButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            _vm.SelectTheme(id);
        }
    }

    private void OnColorModeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ThemeColorMode mode })
        {
            _vm.SelectColorMode(mode);
        }
    }

    private void OnAddFavoriteClick(object sender, RoutedEventArgs e) => _vm.AddFavoriteFolder();

    private void OnRemoveFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
        {
            _vm.RemoveFavoriteFolder(path);
        }
    }

    private void OnReindexClick(object sender, RoutedEventArgs e) => _vm.TriggerReindexNow();
    private void OnInstallTaskClick(object sender, RoutedEventArgs e) => _vm.InstallElevatedTask();
    private void OnUninstallTaskClick(object sender, RoutedEventArgs e) => _vm.UninstallElevatedTask();
}
