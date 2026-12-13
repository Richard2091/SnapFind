using System.Windows.Automation;
using SnapFind.Platform.Win32.Threading;

namespace SnapFind.Platform.Win32.Hooks;

/// <summary>
/// Zero-injection UI Automation ElementFromPoint hit-tester verifying Explorer/Desktop blank background double-clicks.
/// </summary>
public sealed class ExplorerBlankHitTester
{
    private readonly StaWorkerQueue _staWorker;

    public ExplorerBlankHitTester(StaWorkerQueue staWorker)
    {
        _staWorker = staWorker;
    }

    public static bool IsBlankSpaceElement(ControlType controlType, string? className)
    {
        if (controlType == ControlType.ListItem ||
            controlType == ControlType.DataItem ||
            controlType == ControlType.TreeItem ||
            controlType == ControlType.Header ||
            controlType == ControlType.HeaderItem ||
            controlType == ControlType.ScrollBar ||
            controlType == ControlType.Thumb ||
            controlType == ControlType.Button ||
            controlType == ControlType.Edit ||
            controlType == ControlType.ToolBar ||
            controlType == ControlType.MenuItem ||
            controlType == ControlType.TabItem ||
            controlType == ControlType.Text)
        {
            return false;
        }

        if (controlType == ControlType.List)
        {
            return className is "UIItemsView" or "SysListView32" or "SHELLDLL_DefView" or null or "";
        }

        if (controlType == ControlType.Pane)
        {
            return className is "DirectUIHWND" or "SHELLDLL_DefView" or "UIItemsView" or "SysListView32";
        }

        return false;
    }

    public async Task<bool> IsBlankDoubleClickAsync(int screenX, int screenY, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _staWorker.InvokeAsync(() =>
            {
                AutomationElement? el = AutomationElement.FromPoint(new System.Windows.Point(screenX, screenY));
                if (el is null)
                {
                    return false;
                }

                ControlType type = el.Current.ControlType;
                string cls = el.Current.ClassName ?? string.Empty;
                return IsBlankSpaceElement(type, cls);
            }, StaWorkerQueue.DefaultTimeout, "UIA.BlankDoubleClickHitTest", cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }
}
