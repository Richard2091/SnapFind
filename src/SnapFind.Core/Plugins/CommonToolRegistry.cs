using System.Text.Json;
using SnapFind.PluginSdk;

namespace SnapFind.Core.Plugins;

public sealed record CommonToolDefinition(
    string Id, string Name, string Description, IReadOnlyList<string> Aliases, string? PluginName = null);

/// <summary>Built once during extension loading. Searching this catalog never invokes a plugin.</summary>
public sealed class CommonToolRegistry
{
    public static IReadOnlyList<CommonToolDefinition> BuiltIns { get; } = Array.AsReadOnly<CommonToolDefinition>(
    [
        new("cmd", "命令提示符", "在当前目录打开命令提示符", ["cmd"]),
        new("cmda", "命令提示符（管理员）", "请求管理员权限后打开命令提示符", ["cmda"]),
        new("psh", "系统脚本终端", "在当前目录打开系统脚本终端", ["psh", "powershell"]),
        new("psha", "系统脚本终端（管理员）", "请求管理员权限后打开系统脚本终端", ["psha", "powershella"]),
        new("hosts", "本机主机映射文件", "用记事本打开域名与地址映射文件", ["hosts"]),
        new("taskmgr", "任务管理器", "查看运行中的应用和系统资源使用情况", ["taskmgr"]),
        new("notepad", "记事本", "打开文本编辑器", ["notepad"]),
        new("calc", "计算器", "打开系统计算器", ["calc"]),
        new("opt", "打开设置", "管理外观、快捷键、常用工具与文件索引", ["opt"]),
        new("uninstall", "程序和功能", "打开已安装程序的管理面板", ["uninstall"]),
        new("connections", "网络连接", "查看本机网络适配器", ["connections"])
    ]);

    private readonly List<CommonToolDefinition> _tools = [.. BuiltIns];
    private readonly HashSet<string> _aliases = new(BuiltIns.SelectMany(tool => tool.Aliases)
        .Concat(["settings", "diag", "reindex", "quit"]), StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ISnapFindPlugin> _plugins = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<CommonToolDefinition> Tools => _tools;

    internal string? Register(PluginManifest manifest, ISnapFindPlugin plugin)
    {
        if (manifest.Tools is not { } entries) return null;
        if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() > 32)
            return "常用工具声明必须为数组，每个插件最多注册 32 项";
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries.EnumerateArray())
        {
            string? id = Read(entry, "id");
            string? name = Read(entry, "name");
            string? description = Read(entry, "description");
            if (!PluginManifest.IsValidId(id) || name is not { Length: > 0 and <= 32 } || name.Any(char.IsControl)
                || description is { Length: > 128 } || description?.Any(char.IsControl) == true
                || !entry.TryGetProperty("aliases", out var aliases) || aliases.ValueKind != JsonValueKind.Array
                || aliases.GetArrayLength() is < 1 or > 8)
            {
                warnings.Add("已忽略无效的常用工具声明");
                continue;
            }
            string key = $"plugin:{plugin.Metadata.Id}:{id}";
            string[] names = aliases.EnumerateArray()
                .Select(a => a.ValueKind == JsonValueKind.String ? a.GetString()!.Trim() : string.Empty)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (names.Any(alias => !PluginManifest.IsValidTrigger(alias, out _) || _aliases.Contains(alias))
                || !_plugins.TryAdd(key, plugin))
            {
                warnings.Add($"常用工具 {id} 的标识或别名无效或已被占用");
                continue;
            }
            _aliases.UnionWith(names);
            _tools.Add(new(key, name, description ?? "执行插件提供的动作", names, plugin.Metadata.Name));
        }
        return warnings.Count == 0 ? null : string.Join("；", warnings);
    }

    private static string? Read(JsonElement entry, string field) =>
        entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(field, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

    public async Task ExecutePluginToolAsync(string id, CancellationToken ct = default)
    {
        if (!_plugins.TryGetValue(id, out var plugin)) throw new InvalidOperationException("工具所属插件未加载。");
        var tool = _tools.First(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
        if (plugin is ScriptPluginHost script)
        {
            await script.ExecuteToolAsync(tool.Id, ct).ConfigureAwait(false);
            return;
        }
        await plugin.ExecuteAsync(new(tool.Id, tool.Name, tool.Description, 0), null, ct).ConfigureAwait(false);
    }
}
