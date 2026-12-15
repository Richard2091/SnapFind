using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Win32;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;

namespace SnapFind.App.Views;

public partial class SettingsWindow : FluentWindow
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
        SyncTitleBarTheme();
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
        SyncTitleBarTheme();
        _vm.RefreshAll();
    }

    private void SyncTitleBarTheme()
    {
        if (_hwnd == 0) return;

        DwmBackdropHelper.ApplyDarkTitleBar(_hwnd, _themeManager.IsDarkMode);
        if (DwmBackdropHelper.IsWindows11OrGreater)
        {
            DwmBackdropHelper.ApplyBackdrop(_hwnd, SnapFindBackdropKind.Mica, _themeManager.IsDarkMode);
        }
    }

    private void OnNavItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string raw } && int.TryParse(raw, out int index))
        {
            if (_vm.SelectedNavIndex != index)
            {
                // Each page starts at the top so its cards can cascade in from a clean slate.
                SmoothScroll.ResetToTop(ContentScroller);
            }

            _vm.SelectedNavIndex = index;
        }
    }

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

    private void OnBrowseFavoriteClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择要收藏的文件夹",
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            _vm.AddFavoriteFolder(dialog.FolderName);
        }
    }

    private void OnAddFavoriteClick(object sender, RoutedEventArgs e) => _vm.AddFavoriteFolder();

    private void OnOpenFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path })
        {
            _vm.OpenFavoriteFolder(path);
        }
    }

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
    private void OnCopyDiagnosticsClick(object sender, RoutedEventArgs e) => _ = _vm.CopyDiagnosticsAsync();
}
