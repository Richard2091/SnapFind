using SnapFind.Core.Frecency;

namespace SnapFind.Core.Search;

public sealed record LauncherActionItem(
    string ActionId,
    string Title,
    string ShortcutHint,
    bool IsDefault = false);

/// <summary>
/// Builds Listary-style secondary action menus for launcher items.
/// </summary>
public static class LauncherActionModel
{
    public static IReadOnlyList<LauncherActionItem> BuildActionsForItem(
        string itemKey,
        bool isDir,
        string sourceKind,
        bool isFavoriteFolder = false)
    {
        if (sourceKind == "calc")
        {
            return [new LauncherActionItem("open", "复制计算结果", "Enter", IsDefault: true)];
        }

        if (sourceKind == "system")
        {
            return [new LauncherActionItem("open", "执行系统命令", "Enter", IsDefault: true)];
        }

        var actions = new List<LauncherActionItem>
        {
            new("open", sourceKind == "app" ? "启动应用" : "打开", "Enter", IsDefault: true)
        };

        if (FrecencyStore.IsLocalFileSystemPath(itemKey))
        {
            actions.Add(new LauncherActionItem("reveal", "在资源管理器中定位", "Ctrl+Enter"));
            actions.Add(new LauncherActionItem("copy_path", "复制完整路径", "Ctrl+C"));
            actions.Add(new LauncherActionItem("open_terminal", "在此处打开终端", "Ctrl+T"));

            if (!isDir)
            {
                actions.Add(new LauncherActionItem("run_as_admin", "以管理员身份运行", "Ctrl+Shift+Enter"));
            }
            else
            {
                actions.Add(new LauncherActionItem(
                    "toggle_favorite",
                    isFavoriteFolder ? "移出收藏目录" : "添加到收藏目录",
                    "Ctrl+D"));
            }

            actions.Add(new LauncherActionItem("properties", "属性", "Alt+Enter"));
        }

        return actions;
    }
}
