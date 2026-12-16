using System.Text.Json;
using SnapFind.Core.Search;
using SnapFind.Core.Search.Sorting;

namespace SnapFind.Core.Plugins;

public sealed record ResultType(string Kind, string Label);

/// <summary>只决定展示标签。插件加载完成后，搜索逐项仅按扩展名查表。</summary>
public sealed class ResultTypeRegistry
{
    private readonly Dictionary<string, ResultType> _extensions = new(StringComparer.OrdinalIgnoreCase);

    public static ResultTypeRegistry Default { get; } = new();
    public int Count => _extensions.Count;

    internal string? Register(PluginManifest manifest)
    {
        if (manifest.FileTypes is not { } declarations) return null;
        if (declarations.ValueKind != JsonValueKind.Array)
        {
            return "文件类型声明必须是数组";
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        foreach (JsonElement entry in declarations.EnumerateArray())
        {
            string? id = ReadString(entry, "id");
            string? label = ReadString(entry, "label");
            if (!PluginManifest.IsValidId(id) || label is not { Length: > 0 and <= 32 }
                || label.Any(char.IsControl)
                || !entry.TryGetProperty("extensions", out JsonElement extensions)
                || extensions.ValueKind != JsonValueKind.Array || extensions.GetArrayLength() == 0
                || !ids.Add(id!))
            {
                warnings.Add("已忽略无效或重复的类型声明，需提供标识、标签及扩展名");
                continue;
            }

            var type = new ResultType($"type:{manifest.Id}:{id}", label);
            foreach (JsonElement value in extensions.EnumerateArray())
            {
                string? ext = value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;
                if (ext is not { Length: >= 2 and <= 33 } || ext[0] != '.'
                    || ext.Skip(1).Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '+')))
                {
                    warnings.Add("已忽略无效文件扩展名");
                }
                else if (!_extensions.TryAdd(ext, type))
                {
                    warnings.Add($"扩展名 {ext} 已注册，沿用先加载的类型");
                }
            }
        }

        return warnings.Count == 0 ? null : string.Join("；", warnings.Distinct());
    }

    private static string? ReadString(JsonElement entry, string name)
        => entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

    public ResultType Resolve(UnifiedSearchItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.DelegatesExecution && item.PluginId is not null)
        {
            return new($"plugin:{item.PluginId}", "插件");
        }

        if (item.IsDir) return new("folder", "目录");
        if (_extensions.Count > 0 && string.Equals(item.SourceKind, "file", StringComparison.OrdinalIgnoreCase))
        {
            string ext = Path.GetExtension(string.IsNullOrEmpty(item.Title) ? item.ItemKey : item.Title);
            if (_extensions.TryGetValue(ext, out ResultType? registered)) return registered;
        }

        return ResultCategoryClassifier.Classify(item) switch
        {
            ResultCategory.Application => new("app", "应用"),
            ResultCategory.Folder => new("folder", "目录"),
            ResultCategory.Image => new("image", "图片"),
            ResultCategory.Video => new("video", "视频"),
            ResultCategory.Audio => new("audio", "音频"),
            ResultCategory.Document => new("document", "文档"),
            ResultCategory.Archive => new("archive", "压缩包"),
            ResultCategory.Executable => new("executable", "程序"),
            ResultCategory.Code => new("code", "代码"),
            ResultCategory.File => new("file", "文件"),
            _ => item.SourceKind switch
            {
                "system" => new("system", "命令"),
                "calc" => new("calc", "计算"),
                "plugin" or "script" => new("plugin", "插件"),
                _ => new("unknown", "未知")
            }
        };
    }
}
