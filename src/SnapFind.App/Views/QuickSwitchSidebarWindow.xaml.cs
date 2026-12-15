using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Dialogs;

namespace SnapFind.App.Views;

public partial class QuickSwitchSidebarWindow : Window
{
    private readonly QuickSwitchViewModel _vm;
    private readonly ThemeManager _themeManager;
    private QuickSwitchFolderItem? _pressedItem;
    private nint _hwnd;
    private bool _allowClose;

    public QuickSwitchSidebarWindow(QuickSwitchViewModel viewModel, ThemeManager themeManager)
    {
        InitializeComponent();
        _vm = viewModel;
        _themeManager = themeManager;
        DataContext = _vm;
        _themeManager.ThemeChanged += OnThemeChanged;
    }

    public nint WindowHwnd => _hwnd;

    public void ForceCloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        DwmBackdropHelper.SetNoActivateStyle(_hwnd, true);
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
        // Layered rounded sidebar draws via DynamicResource brushes.
    }

    public void ShowForDialog(FileDialogInfo info)
    {
        ApplyDockBounds(info.DockBounds);
        _vm.BeginAttachToDialog(info);

        if (!IsVisible)
        {
            SurfaceAnimator.PrepareForShow(ShadowHost);
            Show();
            SurfaceAnimator.Enter(ShadowHost, fromScale: 0.985, offsetX: -12, offsetY: 0, origin: new Point(0, 0.5));
        }

        if (_hwnd != 0)
        {
            DwmBackdropHelper.SetNoActivateStyle(_hwnd, true);
        }

        _ = _vm.RefreshFoldersAsync();
    }

    public Task ShowForDialogAsync(FileDialogInfo info)
    {
        ShowForDialog(info);
        return Task.CompletedTask;
    }

    public void UpdateBounds(FileDialogInfo info)
    {
        ApplyDockBounds(info.DockBounds);
    }

    private void ApplyDockBounds(DockLayoutResult dock)
    {
        // The dock rect is the visible card. Keep the dialog-facing side narrow (inside the dock gap)
        // so the transparent shadow margin never covers or steals clicks from the dialog.
        const double FacingPad = 4;
        const double OuterPad = 24;
        Thickness pad = dock.DockedOnLeft
            ? new Thickness(OuterPad, 18, FacingPad, 30)
            : new Thickness(FacingPad, 18, OuterPad, 30);

        ShadowHost.Padding = pad;
        Left = dock.LeftDip - pad.Left;
        Top = dock.TopDip - pad.Top;
        Width = dock.WidthDip + pad.Left + pad.Right;
        Height = dock.HeightDip + pad.Top + pad.Bottom;
    }

    private void OnSearchBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_hwnd != 0)
        {
            DwmBackdropHelper.SetNoActivateStyle(_hwnd, false);
            Activate();
        }

        QsSearchBox.Focus();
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
            _ = _vm.JumpSelectedAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _vm.QueryText = string.Empty;
            if (_hwnd != 0)
            {
                DwmBackdropHelper.SetNoActivateStyle(_hwnd, true);
            }

            e.Handled = true;
        }
    }

    private void OnFolderListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        ListBoxItem? container = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (container?.DataContext is not QuickSwitchFolderItem item)
        {
            _pressedItem = null;
            return;
        }

        // WS_EX_NOACTIVATE prevents WPF ListBoxItem's default focus-based selection from running;
        // explicitly update selection immediately so visual highlight renders on press.
        _pressedItem = item;
        FolderList.SelectedItem = item;
        container.IsSelected = true;
        _vm.SelectedItem = item;
        e.Handled = true;
    }

    private void OnFolderListPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        QuickSwitchFolderItem? pressed = _pressedItem;
        _pressedItem = null;

        ListBoxItem? container = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (container?.DataContext is not QuickSwitchFolderItem item || !ReferenceEquals(item, pressed))
        {
            return;
        }

        if (_hwnd != 0)
        {
            DwmBackdropHelper.SetNoActivateStyle(_hwnd, true);
        }

        FolderList.SelectedItem = item;
        container.IsSelected = true;
        _vm.SelectedItem = item;
        _ = _vm.JumpToItemAsync(item);
        e.Handled = true;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? source) where T : DependencyObject
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (cur is T match)
            {
                return match;
            }

            cur = cur is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }

        return null;
    }
}
