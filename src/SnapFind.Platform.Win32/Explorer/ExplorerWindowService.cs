using System.Runtime.InteropServices;
using SnapFind.Platform.Win32.Threading;

namespace SnapFind.Platform.Win32.Explorer;

public sealed record OpenExplorerFolder(
    string Name,
    string Path,
    nint WindowHwnd,
    bool IsActiveTab);

/// <summary>
/// Reads open Explorer windows/tabs via COM IShellWindows on the isolated STA worker (300 ms hard timeout),
/// including Win11 multi-tab ShellTabWindowClass active tab resolution.
/// </summary>
public sealed class ExplorerWindowService
{
    private static readonly TimeSpan ExplorerTimeout = TimeSpan.FromMilliseconds(300);
    private static readonly Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidIShellBrowser = new("000214E2-0000-0000-C000-000000000046");

    private readonly StaWorkerQueue _staWorker;

    public ExplorerWindowService(StaWorkerQueue staWorker)
    {
        _staWorker = staWorker;
    }

    public static bool TryParseFileLocationUrl(string? locationUrl, out string localPath)
    {
        localPath = string.Empty;
        if (string.IsNullOrWhiteSpace(locationUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(locationUrl.Trim(), UriKind.Absolute, out Uri? uri) || !uri.IsFile)
        {
            return false;
        }

        string candidate = uri.LocalPath;
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        if (candidate.Length > 3)
        {
            candidate = candidate.TrimEnd('\\');
        }

        localPath = candidate;
        return true;
    }

    public async Task<IReadOnlyList<OpenExplorerFolder>> GetOpenExplorerFoldersAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _staWorker.InvokeAsync(
                EnumerateExplorerFoldersSta,
                ExplorerTimeout,
                "IShellWindows.Enumerate",
                cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return [];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (Exception ex)
        {
            _staWorker.RecordDegradation("ISHELLWINDOWS_ERR", ex.Message);
            return [];
        }
    }

    public async Task<string?> GetActiveExplorerPathAsync(nint explorerHwnd, CancellationToken cancellationToken = default)
    {
        if (explorerHwnd == 0) return null;

        IReadOnlyList<OpenExplorerFolder> open = await GetOpenExplorerFoldersAsync(cancellationToken).ConfigureAwait(false);
        OpenExplorerFolder? activeTab = open.FirstOrDefault(f => f.WindowHwnd == explorerHwnd && f.IsActiveTab)
                                        ?? open.FirstOrDefault(f => f.WindowHwnd == explorerHwnd);
        return activeTab?.Path;
    }

    public async Task<bool> NavigateExplorerWindowAsync(nint explorerHwnd, string targetDir, CancellationToken cancellationToken = default)
    {
        if (explorerHwnd == 0 || string.IsNullOrWhiteSpace(targetDir)) return false;

        try
        {
            return await _staWorker.InvokeAsync(
                () => NavigateExplorerWindowSta(explorerHwnd, targetDir),
                StaWorkerQueue.DefaultTimeout,
                "IShellWindows.Navigate",
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }
    }

    private static List<OpenExplorerFolder> EnumerateExplorerFoldersSta()
    {
        var results = new List<(OpenExplorerFolder Folder, int ZOrder)>();
        Dictionary<nint, int> zOrderMap = BuildTopLevelZOrderMap();
        Dictionary<nint, nint> activeTabCache = [];

        object? shellWindowsObj = null;
        try
        {
            shellWindowsObj = Activator.CreateInstance<ShellWindowsClass>();
            if (shellWindowsObj is not IShellWindows shellWindows)
            {
                return [];
            }

            int count = shellWindows.Count;
            for (int i = 0; i < count; i++)
            {
                object? itemObj = null;
                try
                {
                    itemObj = shellWindows.Item(i);
                    if (itemObj is not IWebBrowser2 browser)
                    {
                        continue;
                    }

                    nint topHwnd = checked((nint)browser.HWND);
                    if (topHwnd == 0) continue;

                    string className = Win32Native.GetWindowClassName(topHwnd);
                    if (!string.Equals(className, "CabinetWClass", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!TryParseFileLocationUrl(browser.LocationURL, out string localPath))
                    {
                        continue;
                    }

                    if (!activeTabCache.TryGetValue(topHwnd, out nint visibleTabHwnd))
                    {
                        visibleTabHwnd = FindVisibleShellTabWindow(topHwnd);
                        activeTabCache[topHwnd] = visibleTabHwnd;
                    }

                    bool isActiveTab = true;
                    if (visibleTabHwnd != 0)
                    {
                        nint tabHwnd = TryGetShellBrowserTabHwnd(itemObj);
                        if (tabHwnd != 0)
                        {
                            isActiveTab = tabHwnd == visibleTabHwnd;
                        }
                    }

                    string folderName = System.IO.Path.GetFileName(localPath);
                    if (string.IsNullOrEmpty(folderName))
                    {
                        folderName = localPath;
                    }

                    int zOrder = zOrderMap.TryGetValue(topHwnd, out int z) ? z : int.MaxValue;
                    results.Add((new OpenExplorerFolder(folderName, localPath, topHwnd, isActiveTab), zOrder));
                }
                catch (COMException)
                {
                    // Explorer tab/window closed mid-enumeration; skip safely.
                }
                finally
                {
                    if (itemObj is not null && Marshal.IsComObject(itemObj))
                    {
                        Marshal.ReleaseComObject(itemObj);
                    }
                }
            }
        }
        finally
        {
            if (shellWindowsObj is not null && Marshal.IsComObject(shellWindowsObj))
            {
                Marshal.ReleaseComObject(shellWindowsObj);
            }
        }

        // Order by Z-order (foreground-most first), active tab first within each window, deduplicating paths.
        results.Sort(static (a, b) =>
        {
            int zCmp = a.ZOrder.CompareTo(b.ZOrder);
            if (zCmp != 0) return zCmp;
            return b.Folder.IsActiveTab.CompareTo(a.Folder.IsActiveTab);
        });

        var deduped = new List<OpenExplorerFolder>(results.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((OpenExplorerFolder folder, _) in results)
        {
            if (seen.Add(folder.Path))
            {
                deduped.Add(folder);
            }
        }

        return deduped;
    }

    private static bool NavigateExplorerWindowSta(nint explorerHwnd, string targetDir)
    {
        object? shellWindowsObj = null;
        try
        {
            shellWindowsObj = Activator.CreateInstance<ShellWindowsClass>();
            if (shellWindowsObj is not IShellWindows shellWindows) return false;

            nint visibleTab = FindVisibleShellTabWindow(explorerHwnd);
            int count = shellWindows.Count;
            IWebBrowser2? fallbackMatch = null;

            for (int i = 0; i < count; i++)
            {
                object? itemObj = null;
                try
                {
                    itemObj = shellWindows.Item(i);
                    if (itemObj is not IWebBrowser2 browser) continue;

                    nint topHwnd = checked((nint)browser.HWND);
                    if (topHwnd != explorerHwnd) continue;

                    if (visibleTab != 0 && TryGetShellBrowserTabHwnd(itemObj) == visibleTab)
                    {
                        object empty = Type.Missing;
                        object url = targetDir;
                        browser.Navigate2(ref url, ref empty, ref empty, ref empty, ref empty);
                        return true;
                    }

                    fallbackMatch ??= browser;
                }
                catch (COMException)
                {
                }
            }

            if (fallbackMatch is not null)
            {
                object empty = Type.Missing;
                object url = targetDir;
                fallbackMatch.Navigate2(ref url, ref empty, ref empty, ref empty, ref empty);
                return true;
            }

            return false;
        }
        finally
        {
            if (shellWindowsObj is not null && Marshal.IsComObject(shellWindowsObj))
            {
                Marshal.ReleaseComObject(shellWindowsObj);
            }
        }
    }

    private static nint FindVisibleShellTabWindow(nint cabinetHwnd)
    {
        nint child = 0;
        while (true)
        {
            child = Win32Native.FindWindowExW(cabinetHwnd, child, "ShellTabWindowClass", null);
            if (child == 0) break;
            if (Win32Native.IsWindowVisible(child))
            {
                return child;
            }
        }

        return 0;
    }

    private static nint TryGetShellBrowserTabHwnd(object shellBrowserItem)
    {
        if (shellBrowserItem is not IComServiceProvider sp)
        {
            return 0;
        }

        Guid sid = SidSTopLevelBrowser;
        Guid iid = IidIShellBrowser;
        if (sp.QueryService(ref sid, ref iid, out object? browserObj) != 0 || browserObj is null)
        {
            return 0;
        }

        try
        {
            if (browserObj is IShellBrowser sb && sb.GetWindow(out nint hwnd) == 0)
            {
                return hwnd;
            }

            return 0;
        }
        finally
        {
            if (Marshal.IsComObject(browserObj))
            {
                Marshal.ReleaseComObject(browserObj);
            }
        }
    }

    private static Dictionary<nint, int> BuildTopLevelZOrderMap()
    {
        var map = new Dictionary<nint, int>();
        nint cur = Win32Native.GetTopWindow(0);
        int z = 0;
        while (cur != 0 && z < 512)
        {
            map[cur] = z++;
            cur = Win32Native.GetWindow(cur, Win32Native.GwHwndNext);
        }

        return map;
    }
}
