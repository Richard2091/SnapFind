using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Hooks;

namespace SnapFind.App.Views;

public partial class ExplorerMiniSearchWindow : Window
{
    private readonly ExplorerMiniSearchViewModel _vm;
    private readonly DirectTypeKeyBuffer _keyBuffer;
    private readonly ThemeManager _themeManager;
    private nint _hwnd;
    private bool _allowClose;

    public ExplorerMiniSearchWindow(
        ExplorerMiniSearchViewModel viewModel,
        DirectTypeKeyBuffer keyBuffer,
        ThemeManager themeManager)
    {
        InitializeComponent();
        _vm = viewModel;
        _keyBuffer = keyBuffer;
        _themeManager = themeManager;
        DataContext = _vm;

        IsVisibleChanged += (_, _) => VisibilityStateChanged?.Invoke(_hwnd, IsVisible);
        _themeManager.ThemeChanged += OnThemeChanged;
        _vm.RequestCloseAndRestoreFocus += CloseAndRestoreExplorer;
        TextCompositionManager.AddPreviewTextInputUpdateHandler(MiniSearchBox, OnImePreEditUpdate);
    }

    public event Action<nint, bool>? VisibilityStateChanged;

    public void ForceCloseForExit()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
    }

    private void OnThemeChanged(bool isDarkMode, SnapFindBackdropKind backdropKind)
    {
        // Layered rounded mini search draws via DynamicResource brushes.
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

        _themeManager.ThemeChanged -= OnThemeChanged;
        _vm.RequestCloseAndRestoreFocus -= CloseAndRestoreExplorer;
        TextCompositionManager.RemovePreviewTextInputUpdateHandler(MiniSearchBox, OnImePreEditUpdate);
        base.OnClosing(e);
    }

    public async Task ShowForExplorerAsync(nint explorerHwnd)
    {
        // Drain all rapid keystrokes buffered during activation before showing the window so
        // focus transfer and UI state start immediately without waiting for COM scope resolution.
        string initial = _keyBuffer.CompleteTransitionAndDrain();
        _vm.BeginSession(explorerHwnd, initial);

        PositionAtExplorerBottomRight(explorerHwnd);
        bool wasVisible = IsVisible;
        if (!wasVisible)
        {
            SurfaceAnimator.PrepareForShow(ShadowHost);
        }

        VisibilityStateChanged?.Invoke(_hwnd, true);
        Show();
        VisibilityStateChanged?.Invoke(_hwnd, true);
        if (!wasVisible)
        {
            // Anchored bottom-right of Explorer: rise up gently from that corner.
            SurfaceAnimator.Enter(ShadowHost, fromScale: 0.97, offsetY: 0, origin: new Point(1, 1));
        }

        DwmBackdropHelper.ForceActivateWindow(_hwnd);
        Activate();
        MiniSearchBox.Focus();
        Keyboard.Focus(MiniSearchBox);
        MiniSearchBox.CaretIndex = MiniSearchBox.Text.Length;

        await _vm.ResolveScopeAndSearchAsync().ConfigureAwait(true);

        if (IsVisible)
        {
            DwmBackdropHelper.ForceActivateWindow(_hwnd);
            MiniSearchBox.Focus();
            Keyboard.Focus(MiniSearchBox);
        }
    }

    public void HandleForwardedKey(MiniPopupForwardedKey key)
    {
        if (!IsVisible)
        {
            return;
        }

        DwmBackdropHelper.ForceActivateWindow(_hwnd);
        Activate();
        MiniSearchBox.Focus();
        Keyboard.Focus(MiniSearchBox);

        switch (key)
        {
            case MiniPopupForwardedKey.Backspace:
                ApplyBackspaceInBox();
                break;
            case MiniPopupForwardedKey.Delete:
                ApplyDeleteInBox();
                break;
            case MiniPopupForwardedKey.Escape:
                CloseAndRestoreExplorer();
                break;
            case MiniPopupForwardedKey.Enter:
                _vm.ExecuteSelected();
                break;
            case MiniPopupForwardedKey.Up:
                _vm.MoveSelection(-1);
                if (_vm.SelectedItem is not null) MiniResultsList.ScrollIntoView(_vm.SelectedItem);
                break;
            case MiniPopupForwardedKey.Down:
                _vm.MoveSelection(+1);
                if (_vm.SelectedItem is not null) MiniResultsList.ScrollIntoView(_vm.SelectedItem);
                break;
            case MiniPopupForwardedKey.Tab:
                Hide();
                _vm.ExpandToMainLauncher();
                break;
        }
    }

    public void HandleForwardedChar(char ch)
    {
        if (!IsVisible)
        {
            return;
        }

        DwmBackdropHelper.ForceActivateWindow(_hwnd);
        Activate();
        MiniSearchBox.Focus();
        Keyboard.Focus(MiniSearchBox);

        string text = MiniSearchBox.Text ?? string.Empty;
        int start = Math.Clamp(MiniSearchBox.SelectionStart, 0, text.Length);
        int len = Math.Clamp(MiniSearchBox.SelectionLength, 0, text.Length - start);
        string updated = string.Concat(text.AsSpan(0, start), new ReadOnlySpan<char>(in ch), text.AsSpan(start + len));
        MiniSearchBox.Text = updated;
        MiniSearchBox.CaretIndex = start + 1;
    }

    private void ApplyBackspaceInBox()
    {
        string text = MiniSearchBox.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        int selLen = MiniSearchBox.SelectionLength;
        if (selLen > 0)
        {
            int start = Math.Clamp(MiniSearchBox.SelectionStart, 0, text.Length);
            int len = Math.Clamp(selLen, 0, text.Length - start);
            MiniSearchBox.Text = text.Remove(start, len);
            MiniSearchBox.CaretIndex = start;
            return;
        }

        int caret = Math.Clamp(MiniSearchBox.CaretIndex, 0, text.Length);
        if (caret > 0)
        {
            MiniSearchBox.Text = text.Remove(caret - 1, 1);
            MiniSearchBox.CaretIndex = caret - 1;
        }
    }

    private void ApplyDeleteInBox()
    {
        string text = MiniSearchBox.Text ?? string.Empty;
        if (text.Length == 0)
        {
            return;
        }

        int selLen = MiniSearchBox.SelectionLength;
        if (selLen > 0)
        {
            int start = Math.Clamp(MiniSearchBox.SelectionStart, 0, text.Length);
            int len = Math.Clamp(selLen, 0, text.Length - start);
            MiniSearchBox.Text = text.Remove(start, len);
            MiniSearchBox.CaretIndex = start;
            return;
        }

        int caret = Math.Clamp(MiniSearchBox.CaretIndex, 0, text.Length);
        if (caret < text.Length)
        {
            MiniSearchBox.Text = text.Remove(caret, 1);
            MiniSearchBox.CaretIndex = caret;
        }
    }

    private void PositionAtExplorerBottomRight(nint explorerHwnd)
    {
        Rect work = DwmBackdropHelper.TryGetMonitorWorkAreaDip(explorerHwnd, out double l, out double t, out double r, out double btm)
            ? new Rect(l, t, r - l, btm - t) : SystemParameters.WorkArea;
        (double LeftDip, double TopDip, double WidthDip, double HeightDip)? bounds = DwmBackdropHelper.GetWindowBoundsDip(explorerHwnd);

        double cardRight;
        double cardTop;

        if (bounds is { } b && b.WidthDip > 380 && b.HeightDip > 260)
        {
            cardRight = Math.Clamp(b.LeftDip + b.WidthDip - 18, Math.Min(work.Left + 18 + Width, work.Right - 18), work.Right - 18);
            cardTop = Math.Clamp(b.TopDip + b.HeightDip - 238, work.Top + 18, Math.Max(work.Top + 18, work.Bottom - MaxHeight - 18));
        }
        else
        {
            cardRight = work.Right - 24;
            cardTop = Math.Max(work.Top + 18, work.Bottom - MaxHeight - 18);
        }

        Left = cardRight - Width;
        Top = cardTop;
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
        else if ((e.Key == Key.Back || e.Key == Key.Delete) && string.IsNullOrEmpty(MiniSearchBox.Text))
        {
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
