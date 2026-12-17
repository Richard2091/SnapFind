using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Platform.Win32;
using Wpf.Ui.Controls;

namespace SnapFind.App.Views;

public partial class AdvancedSearchWindow : FluentWindow
{
    private readonly LauncherViewModel _model;
    private readonly ThemeManager _theme;
    private WindowState _restoreState = WindowState.Normal;

    public AdvancedSearchWindow(LauncherViewModel model, ThemeManager theme)
    {
        InitializeComponent();
        _model = model;
        _theme = theme;
        DataContext = model;
        _model.SetFilters(null, null);
        Filters.FiltersChanged += (_, _) => _model.SetFilters(Filters.Advanced, Filters.ScopePath);
        _theme.ThemeChanged += ApplyTheme;
        Activated += (_, _) => Filters.RefreshRelativeDates();
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _restoreState = WindowState;
        };
    }

    public void ShowSearch(string query)
    {
        if (!string.IsNullOrWhiteSpace(query)) _model.QueryText = query;
        _model.SetLauncherVisible(true);
        if (!IsVisible)
        {
            SurfaceAnimator.PrepareForShow(Workspace);
            Show();
            SurfaceAnimator.Enter(Workspace, fromScale: 1, offsetY: 6);
        }
        if (WindowState == WindowState.Minimized) WindowState = _restoreState;
        DwmBackdropHelper.ForceActivateWindow(new WindowInteropHelper(this).Handle);
        Activate();
        Query.Focus();
        Query.SelectAll();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTheme(_theme.IsDarkMode, _theme.BackdropKind);
    }

    private void ApplyTheme(bool dark, SnapFindBackdropKind backdrop)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == 0) return;
        DwmBackdropHelper.ApplyDarkTitleBar(handle, dark);
        if (DwmBackdropHelper.IsWindows11OrGreater)
            DwmBackdropHelper.ApplyBackdrop(handle, SnapFindBackdropKind.Mica, dark);
    }

    protected override void OnClosed(EventArgs e)
    {
        _theme.ThemeChanged -= ApplyTheme;
        _ = _model.DisposeAsync().AsTask();
        base.OnClosed(e);
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        Query.Clear();
        Query.Focus();
    }

    private void OnSelection(object sender, SelectionChangedEventArgs e)
    {
        if (Files.SelectedItem is { } item) Files.ScrollIntoView(item);
    }

    private void OnQueryKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            _model.MoveSelection(e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
        }
        else OnFilesKey(sender, e);
    }

    private void OnFilesKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (!e.IsRepeat) _ = _model.ExecuteSelectedAsync(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Files, source) is ListBoxItem)
            _ = _model.ExecuteSelectedAsync();
    }

    private void OnOpen(object sender, RoutedEventArgs e) => _ = _model.ExecuteSelectedAsync();
    private void OnLocate(object sender, RoutedEventArgs e) => _ = _model.ExecuteSelectedAsync(true);
}
