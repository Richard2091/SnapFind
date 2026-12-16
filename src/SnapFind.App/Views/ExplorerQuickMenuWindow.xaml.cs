using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using SnapFind.App.Motion;
using SnapFind.App.Services;
using SnapFind.App.ViewModels;
using SnapFind.Core.Frecency;
using SnapFind.Platform.Win32;
using SnapFind.Platform.Win32.Explorer;
using SnapFind.Platform.Win32.Hooks;
using SnapFind.Protocol;

namespace SnapFind.App.Views;

public partial class ExplorerQuickMenuWindow : Window
{
    private readonly ExplorerWindowService _explorerService;
    private readonly FrecencyStore _frecency;
    private readonly ThemeManager _themeManager;
    private readonly Func<IReadOnlyList<string>> _getFavorites;
    private nint _hwnd;
    private nint _targetExplorerHwnd;
    private bool _isDesktop;
    private bool _allowClose;

    public ExplorerQuickMenuWindow(
        ExplorerWindowService explorerService,
        FrecencyStore frecency,
        ThemeManager themeManager,
        Func<IReadOnlyList<string>>? getFavorites = null)
    {
        InitializeComponent();
        _explorerService = explorerService;
        _frecency = frecency;
        _themeManager = themeManager;
        _getFavorites = getFavorites ?? (static () => []);
        _themeManager.ThemeChanged += OnThemeChanged;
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
    }

    private void OnThemeChanged(bool isDarkMode, SnapFindBackdropKind backdropKind)
    {
        // Layered rounded quick menu draws via DynamicResource brushes.
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        if (!_allowClose && IsVisible)
        {
            AnimateHide();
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
        base.OnClosing(e);
    }

    public async Task ShowAtAsync(BlankSpaceDoubleClickEvent evt)
    {
        _targetExplorerHwnd = evt.ExplorerHwnd;
        _isDesktop = evt.IsDesktop;

        IReadOnlyList<OpenExplorerFolder> open = await _explorerService.GetOpenExplorerFoldersAsync().ConfigureAwait(true);
        var items = new List<QuickSwitchFolderItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (OpenExplorerFolder f in open)
        {
            if (seen.Add(f.Path))
            {
                items.Add(new QuickSwitchFolderItem(f.Name, f.Path, "已打开", f.IsActiveTab ? "当前标签页" : "打开", f.IsActiveTab));
            }
        }

        foreach (string favPath in _getFavorites())
        {
            if (string.IsNullOrWhiteSpace(favPath) || !seen.Add(favPath)) continue;
            string favName = Path.GetFileName(favPath.TrimEnd('\\'));
            if (string.IsNullOrEmpty(favName)) favName = favPath;
            items.Add(new QuickSwitchFolderItem(favName, favPath, "收藏", "收藏", false));
        }

        foreach (HotMatch hot in _frecency.QueryHot(string.Empty, 12))
        {
            if (hot.Entry.IsDir && FrecencyStore.IsLocalFileSystemPath(hot.Entry.ItemKey)
                && !MachineExclusions.IsExcluded(hot.Entry.ItemKey) && seen.Add(hot.Entry.ItemKey))
            {
                items.Add(new QuickSwitchFolderItem(hot.Entry.Title, hot.Entry.ItemKey, "最近", "最近", false));
            }
        }

        if (items.Count == 0)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            items.Add(new QuickSwitchFolderItem("桌面", desktop, "常用", "常用", false));
            items.Add(new QuickSwitchFolderItem("文档", docs, "常用", "常用", false));
        }

        MenuFolderList.ItemsSource = items;
        MenuFolderList.SelectedIndex = 0;

        (double xDip, double yDip) = DwmBackdropHelper.ScreenPixelsToDip(evt.ScreenX, evt.ScreenY, evt.ExplorerHwnd);
        Rect work = DwmBackdropHelper.TryGetMonitorWorkAreaDip(evt.ExplorerHwnd, out double l, out double t, out double r, out double b)
            ? new Rect(l, t, r - l, b - t) : SystemParameters.WorkArea;

        Left = Math.Clamp(xDip + 16, work.Left + 18, Math.Max(work.Left + 18, work.Right - Width - 18));
        Top = Math.Clamp(yDip + 16, work.Top + 18, Math.Max(work.Top + 18, work.Bottom - MaxHeight - 18));

        bool wasVisible = IsVisible;
        if (!wasVisible)
        {
            SurfaceAnimator.PrepareForShow(ShadowHost);
        }

        Show();
        SurfaceAnimator.Enter(ShadowHost, fromScale: 0.95, offsetY: 0, origin: new Point(0, 0));
        DwmBackdropHelper.ForceActivateWindow(_hwnd);
        Activate();
        MenuFolderList.Focus();
    }

    private async Task NavigateToSelectedAsync()
    {
        if (MenuFolderList.SelectedItem is not QuickSwitchFolderItem item)
        {
            return;
        }

        AnimateHide();

        if (_isDesktop || _targetExplorerHwnd == 0)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.Path}\"") { UseShellExecute = true });
        }
        else
        {
            bool ok = await _explorerService.NavigateExplorerWindowAsync(_targetExplorerHwnd, item.Path).ConfigureAwait(true);
            if (!ok)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.Path}\"") { UseShellExecute = true });
            }
        }

        string parent = Path.GetDirectoryName(item.Path) ?? item.Path;
        _ = _frecency.RecordLaunchAsync(item.Path, item.Name, parent, isDir: true, kind: "folder");
    }

    private void AnimateHide() => SurfaceAnimator.Exit(ShadowHost, Hide, toScale: 0.97, offsetY: 0);

    private void OnItemClick(object sender, MouseButtonEventArgs e)
    {
        _ = NavigateToSelectedAsync();
    }

    private void OnMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _ = NavigateToSelectedAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            AnimateHide();
            e.Handled = true;
        }
    }
}
