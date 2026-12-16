using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SnapFind.App.Behaviors;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Dialogs;
using SnapFind.Platform.Win32.Hooks;

namespace SnapFind.App.Views;

public partial class QuickSwitchSidebarWindow : Window, IResizeGripHost
{
    // Keep the dialog-facing side narrow (inside the dock gap) so the transparent shadow margin never covers
    // or steals clicks from the dialog.
    private const double FacingPad = 4;
    private const double OuterPad = 24;

    private readonly QuickSwitchViewModel _vm;
    private readonly ThemeManager _themeManager;
    private QuickSwitchFolderItem? _pressedItem;
    private QuickSwitchFolderItem? _pendingClick;
    private readonly DispatcherTimer _clickTimer = new(DispatcherPriority.Background);
    private bool _doubleClick;
    private bool _jumping;
    private nint _hwnd;
    private bool _allowClose;
    private DockLayoutResult? _dock;
    private double _resizeStartCardWidth;
    private double _resizeStartLeft;
    private bool _resizing;

    public QuickSwitchSidebarWindow(QuickSwitchViewModel viewModel, ThemeManager themeManager)
    {
        InitializeComponent();
        _vm = viewModel;
        _themeManager = themeManager;
        DataContext = _vm;
        _clickTimer.Tick += OnSingleClick;
        IsVisibleChanged += (_, _) => CancelClick();
        _themeManager.ThemeChanged += OnThemeChanged;
    }

    public nint WindowHwnd => _hwnd;

    /// <summary>Raised after the user finishes dragging the outer edge; the argument is the new card width (DIPs).</summary>
    public event Action<double>? SidebarWidthChanged;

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
        CancelClick();
        ApplyDockBounds(info.DockBounds);
        _vm.BeginAttachToDialog(info);

        if (!IsVisible)
        {
            SurfaceAnimator.PrepareForShow(ShadowHost);
            Show();
            SurfaceAnimator.Enter(ShadowHost, fromScale: 0.985, offsetY: 0, origin: new Point(0, 0.5));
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
        if (_resizing)
        {
            return; // the user is dragging the edge; the tracker picks up the new width on the next move
        }

        ApplyDockBounds(info.DockBounds);
    }

    private void ApplyDockBounds(DockLayoutResult dock)
    {
        // The actual window fills the dock rect. Only the detached shadow extends into the gap.
        _dock = dock;
        Thickness pad = dock.DockedOnLeft
            ? new Thickness(OuterPad, 18, FacingPad, 30)
            : new Thickness(FacingPad, 18, OuterPad, 30);

        ShadowHost.Padding = pad;
        Left = dock.LeftDip;
        Top = dock.TopDip;
        Width = dock.WidthDip;
        Height = dock.HeightDip;

        // Only the edge away from the dialog resizes (width only): height and position follow the dialog.
        LeftResizeGrip.Visibility = dock.DockedOnLeft ? Visibility.Visible : Visibility.Collapsed;
        RightResizeGrip.Visibility = dock.DockedOnLeft ? Visibility.Collapsed : Visibility.Visible;
    }

    void IResizeGripHost.BeginGripResize(ResizeEdges edges)
    {
        if (_dock is not { } dock)
        {
            return;
        }

        _resizing = true;
        _resizeStartCardWidth = dock.WidthDip;
        _resizeStartLeft = Left;
    }

    void IResizeGripHost.UpdateGripResize(ResizeEdges edges, Vector totalDelta)
    {
        if (!_resizing || _dock is not { } dock)
        {
            return;
        }

        // Dragging the outer edge outward widens the card; the dialog-facing edge stays put.
        double travel = dock.DockedOnLeft ? -totalDelta.X : totalDelta.X;
        double cardWidth = Math.Round(DockLayoutCalculator.ClampSidebarWidth(_resizeStartCardWidth + travel));
        if (dock.DockedOnLeft)
        {
            Left = _resizeStartLeft + (_resizeStartCardWidth - cardWidth);
        }

        Width = cardWidth;
        _dock = dock with { LeftDip = Left, WidthDip = cardWidth };
    }

    void IResizeGripHost.EndGripResize(ResizeEdges edges)
    {
        if (!_resizing)
        {
            return;
        }

        _resizing = false;
        if (_dock is { } dock && Math.Abs(dock.WidthDip - _resizeStartCardWidth) >= 0.5)
        {
            SidebarWidthChanged?.Invoke(dock.WidthDip);
        }
    }

    private void OnSearchBoxMouseDown(object sender, MouseButtonEventArgs e)
    {
        CancelClick();
        if (_hwnd != 0)
        {
            DwmBackdropHelper.SetNoActivateStyle(_hwnd, false);
            Activate();
        }

        QsSearchBox.Focus();
    }

    private void OnSidebarPreviewKeyDown(object sender, KeyEventArgs e)
    {
        CancelClick();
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
            if (!e.IsRepeat && _vm.SelectedItem is { } item) _ = ActivateItemAsync(item, confirm: true);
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

        if (e.Key is Key.Up or Key.Down && _vm.SelectedItem is { } selected)
            FolderList.ScrollIntoView(selected);
    }

    private void OnFolderListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        ListBoxItem? container = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        QuickSwitchFolderItem? previous = _pendingClick;
        CancelClick();
        if (container?.DataContext is not QuickSwitchFolderItem item)
        {
            return;
        }

        // WS_EX_NOACTIVATE prevents WPF ListBoxItem's default focus-based selection from running;
        // explicitly update selection immediately so visual highlight renders on press.
        _pressedItem = item;
        _doubleClick = e.ClickCount == 2 && item.ContentEquals(previous);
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

        // A single click would navigate and activate the target before the second click arrives.
        // Defer it for the system interval, and disarm it on the next press, key or dialog change.
        e.Handled = true;
        if (_doubleClick)
        {
            _ = ActivateItemAsync(item, confirm: true);
            return;
        }

        _pendingClick = item;
        _clickTimer.Interval = DoubleClickTracker.DoubleClickInterval;
        _clickTimer.Start();
    }

    private void CancelClick()
    {
        _clickTimer.Stop();
        _pressedItem = null;
        _pendingClick = null;
        _doubleClick = false;
    }

    private void OnSingleClick(object? sender, EventArgs e)
    {
        QuickSwitchFolderItem? pending = _pendingClick;
        CancelClick();
        if (_vm.SelectedItem is { } selected && selected.ContentEquals(pending))
            _ = ActivateItemAsync(selected, confirm: false);
    }

    private async Task ActivateItemAsync(QuickSwitchFolderItem item, bool confirm)
    {
        if (_jumping || !IsVisible) return;
        _jumping = true;
        try
        {
            if (_hwnd != 0) DwmBackdropHelper.SetNoActivateStyle(_hwnd, true);
            await _vm.JumpToItemAsync(item, confirm).ConfigureAwait(true);
        }
        finally
        {
            _jumping = false;
        }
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
