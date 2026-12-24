using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Shell;
using Microsoft.Win32;
using SnapFind.App.Behaviors;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Settings;
using SnapFind.Core.Search.Sorting;
using SnapFind.Core.Themes;
using SnapFind.Platform.Win32;
using SnapFind.Protocol;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;

namespace SnapFind.App.Views;

public partial class SettingsWindow : FluentWindow
{
    private readonly SettingsViewModel _vm;
    private readonly ThemeManager _themeManager;
    private readonly WindowLayoutStore? _layoutStore;
    private nint _hwnd;
    private bool _allowClose;

    public SettingsWindow(SettingsViewModel viewModel, ThemeManager themeManager, WindowLayoutStore? layoutStore = null)
    {
        InitializeComponent();
        _vm = viewModel;
        _themeManager = themeManager;
        _layoutStore = layoutStore;
        DataContext = _vm;
        ExternalIndex.IsChecked = RemovablePolicy.Enabled;
        LauncherKeyBox.Committed += _vm.CommitHotKey;
        LauncherKeyBox.Feedback += _vm.ShowFeedback;
        _themeManager.ThemeChanged += OnThemeChanged;
        RestoreLayout();
    }

    private async void OnExternalIndexClick(object sender, RoutedEventArgs e)
    {
        ExternalIndex.IsEnabled = false;
        try
        {
            string? error = await MachineExclusionEditor.SetExternalAsync(ExternalIndex.IsChecked == true).ConfigureAwait(true);
            _vm.ShowFeedback(error ?? "移动盘设置已保存，索引服务将在几秒内更新。");
        }
        finally
        {
            ExternalIndex.IsChecked = RemovablePolicy.Enabled;
            ExternalIndex.IsEnabled = true;
        }
    }

    internal HotKeyRecorder LauncherRecorder => LauncherKeyBox;

    /// <summary>Reopens where the user left it, as long as the title bar still lands on a connected screen.</summary>
    private void RestoreLayout()
    {
        SettingsWindowLayout? layout = _layoutStore?.Current.Settings;
        if (layout is not { Left: { } left, Top: { } top, Width: { } width, Height: { } height })
        {
            return;
        }

        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        width = Math.Clamp(width, MinWidth, Math.Max(MinWidth, virtualScreen.Width));
        height = Math.Clamp(height, MinHeight, Math.Max(MinHeight, virtualScreen.Height));
        if (!virtualScreen.Contains(new Point(left + width / 2.0, top + 16)))
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        if (layout.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void SaveLayout()
    {
        if (_layoutStore is null || !IsVisible)
        {
            return; // hidden: the bounds were already saved when it was hidden
        }

        // RestoreBounds holds the normal-state rectangle while maximized or minimized.
        Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (bounds.IsEmpty)
        {
            return;
        }

        bool maximized = WindowState == WindowState.Maximized;
        _layoutStore.Update(l => l with
        {
            Settings = new SettingsWindowLayout
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = maximized
            }
        });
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
        // Windows 10 ignores the DWM corner preference. Let WPF manage the native region
        // through resizes and maximization while keeping FluentWindow's resize hit zones.
        if (!DwmBackdropHelper.IsWindows11OrGreater && WindowChrome.GetWindowChrome(this) is { } chrome)
        {
            chrome.GlassFrameThickness = new Thickness(0);
            chrome.CornerRadius = new CornerRadius(12);
            BorderThickness = new Thickness(0);
        }
        SyncTitleBarTheme();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        LauncherKeyBox.Finish();
        SaveLayout();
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

    private void OnOpenThemesFolderClick(object sender, RoutedEventArgs e) => _vm.OpenThemesFolder();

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

    private void OnSortCategoryMoved(object sender, ItemMovedEventArgs e) => _vm.MoveSortCategory(e.OldIndex, e.NewIndex);
    private void OnSortRuleMoved(object sender, ItemMovedEventArgs e) => _vm.MoveSortRule(e.OldIndex, e.NewIndex);
    private void OnResetSortingClick(object sender, RoutedEventArgs e) => _vm.ResetSorting();

    private void OnBrowsePriorityFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择规则文件夹", Multiselect = false };
        if (dialog.ShowDialog(this) == true)
        {
            _vm.RulePattern = dialog.FolderName;
        }
    }

    private async void OnAddPriorityRuleClick(object sender, RoutedEventArgs e)
        => await _vm.AddPriorityRuleAsync().ConfigureAwait(true);

    private async void OnRemovePriorityRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileRule rule })
        {
            await _vm.RemovePriorityRuleAsync(rule).ConfigureAwait(true);
        }
    }

    private void OnAddSortCategoryClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ResultCategory category })
        {
            _vm.AddSortCategory(category);
        }
    }

    private void OnRemoveSortCategoryClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortCategoryRow row })
        {
            _vm.RemoveSortCategory(row.Category);
        }
    }

    private void OnSortCategoryUpClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortCategoryRow row })
        {
            _vm.MoveSortCategory(row.Index, row.Index - 1);
        }
    }

    private void OnSortCategoryDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortCategoryRow row })
        {
            _vm.MoveSortCategory(row.Index, row.Index + 1);
        }
    }

    private void OnAddSortRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortCriterion criterion })
        {
            _vm.AddSortRule(criterion);
        }
    }

    private void OnRemoveSortRuleClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortRuleRow row })
        {
            _vm.RemoveSortRule(row.Criterion);
        }
    }

    private void OnSortRuleUpClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortRuleRow row })
        {
            _vm.MoveSortRule(row.Index, row.Index - 1);
        }
    }

    private void OnSortRuleDownClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortRuleRow row })
        {
            _vm.MoveSortRule(row.Index, row.Index + 1);
        }
    }

    private void OnToggleSortDirectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SortRuleRow row })
        {
            _vm.ToggleSortRuleDirection(row.Criterion);
        }
    }

    private void OnReindexClick(object sender, RoutedEventArgs e) => _vm.TriggerReindexNow();
    private void OnInstallTaskClick(object sender, RoutedEventArgs e) => _vm.InstallElevatedTask();
    private void OnUninstallTaskClick(object sender, RoutedEventArgs e) => _vm.UninstallElevatedTask();
    private void OnCopyDiagnosticsClick(object sender, RoutedEventArgs e) => _ = _vm.CopyDiagnosticsAsync();
}
