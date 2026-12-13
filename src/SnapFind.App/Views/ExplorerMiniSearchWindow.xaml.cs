using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFind.App.ViewModels;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Hooks;

namespace SnapFind.App.Views;

public partial class ExplorerMiniSearchWindow : Window
{
    private readonly ExplorerMiniSearchViewModel _vm;
    private readonly DirectTypeKeyBuffer _keyBuffer;
    private nint _hwnd;
    private bool _allowClose;

    public ExplorerMiniSearchWindow(ExplorerMiniSearchViewModel viewModel, DirectTypeKeyBuffer keyBuffer)
    {
        InitializeComponent();
        _vm = viewModel;
        _keyBuffer = keyBuffer;
        DataContext = _vm;

        _vm.RequestCloseAndRestoreFocus += CloseAndRestoreExplorer;
        TextCompositionManager.AddPreviewTextInputUpdateHandler(MiniSearchBox, OnImePreEditUpdate);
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
        DwmBackdropHelper.ApplyBackdrop(_hwnd, SnapFindBackdropKind.Acrylic, darkMode: true);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_allowClose && IsVisible)
        {
            Hide();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _vm.RequestCloseAndRestoreFocus -= CloseAndRestoreExplorer;
        TextCompositionManager.RemovePreviewTextInputUpdateHandler(MiniSearchBox, OnImePreEditUpdate);
        base.OnClosing(e);
    }

    public async Task ShowForExplorerAsync(nint explorerHwnd)
    {
        PositionAtExplorerBottomRight(explorerHwnd);
        Show();
        Activate();

        // Drain all rapid keystrokes buffered during the activation transition in strict FIFO order.
        string initial = _keyBuffer.CompleteTransitionAndDrain();
        await _vm.PrepareAsync(explorerHwnd, initial).ConfigureAwait(true);

        MiniSearchBox.Focus();
        MiniSearchBox.CaretIndex = MiniSearchBox.Text.Length;
    }

    private void PositionAtExplorerBottomRight(nint explorerHwnd)
    {
        Rect work = SystemParameters.WorkArea;
        (double LeftDip, double TopDip, double WidthDip, double HeightDip)? bounds = DwmBackdropHelper.GetWindowBoundsDip(explorerHwnd);

        if (bounds is { } b && b.WidthDip > 380 && b.HeightDip > 260)
        {
            Left = Math.Clamp(b.LeftDip + b.WidthDip - Width - 16, work.Left + 8, work.Right - Width - 8);
            Top = Math.Clamp(b.TopDip + b.HeightDip - 240 - 16, work.Top + 8, work.Bottom - 260);
        }
        else
        {
            Left = work.Right - Width - 20;
            Top = work.Bottom - 280;
        }
    }

    private void OnImePreEditUpdate(object sender, TextCompositionEventArgs e)
    {
        // Support live search if the user manually enables Chinese IME inside the mini popup.
        string composition = e.TextComposition?.CompositionText ?? string.Empty;
        if (!string.IsNullOrEmpty(composition))
        {
            _ = _vm.SearchScopedAsync(MiniSearchBox.Text + composition);
        }
    }

    private void CloseAndRestoreExplorer()
    {
        nint explorerHwnd = _vm.ExplorerHwnd;
        Hide();
        DwmBackdropHelper.TrySetForeground(explorerHwnd);
    }

    private void OnMiniBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down)
        {
            _vm.MoveSelection(+1);
            if (_vm.SelectedItem is not null) MiniResultsList.ScrollIntoView(_vm.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            _vm.MoveSelection(-1);
            if (_vm.SelectedItem is not null) MiniResultsList.ScrollIntoView(_vm.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            _vm.ExecuteSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseAndRestoreExplorer();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab || (e.Key == Key.Right && MiniSearchBox.CaretIndex == MiniSearchBox.Text.Length))
        {
            Hide();
            _vm.ExpandToMainLauncher();
            e.Handled = true;
        }
    }

    private void OnMiniResultDoubleClick(object sender, MouseButtonEventArgs e)
    {
        _vm.ExecuteSelected();
    }
}
