using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFind.App.ViewModels;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Dialogs;

namespace SnapFind.App.Views;

public partial class QuickSwitchSidebarWindow : Window
{
    private readonly QuickSwitchViewModel _vm;
    private nint _hwnd;
    private bool _allowClose;

    public QuickSwitchSidebarWindow(QuickSwitchViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = _vm;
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
        DwmBackdropHelper.ApplyBackdrop(_hwnd, SnapFindBackdropKind.Acrylic, darkMode: true);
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

        base.OnClosing(e);
    }

    public async Task ShowForDialogAsync(FileDialogInfo info)
    {
        ApplyDockBounds(info.DockBounds);
        await _vm.AttachToDialogAsync(info).ConfigureAwait(true);

        if (!IsVisible)
        {
            Show();
        }

        if (_hwnd != 0)
        {
            DwmBackdropHelper.SetNoActivateStyle(_hwnd, true);
        }
    }

    public void UpdateBounds(FileDialogInfo info)
    {
        ApplyDockBounds(info.DockBounds);
    }

    private void ApplyDockBounds(DockLayoutResult dock)
    {
        Left = dock.LeftDip;
        Top = dock.TopDip;
        Width = dock.WidthDip;
        Height = dock.HeightDip;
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

    private void OnFolderListClick(object sender, MouseButtonEventArgs e)
    {
        if (FolderList.SelectedItem is QuickSwitchFolderItem)
        {
            if (_hwnd != 0)
            {
                DwmBackdropHelper.SetNoActivateStyle(_hwnd, true);
            }

            _ = _vm.JumpSelectedAsync();
        }
    }
}
