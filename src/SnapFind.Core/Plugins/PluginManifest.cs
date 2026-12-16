using System.Text.Json;
using System.Text.RegularExpressions;

namespace SnapFind.Core.Plugins;

public enum PluginKind
{
    Dll = 0,
    Script = 1,
    FileTypes = 2
}

public sealed class PluginManifestException(string message) : Exception(message);

/// <summary>
/// <c>plugins/&lt;plugin-id&gt;/plugin.json</c> descriptor for third-party C# DLL and prefix-triggered script plugins.
/// </summary>
public sealed partial record PluginManifest
{
    public const string FileName = "plugin.json";
    public const int MaxScriptTimeoutMs = 1500;
    public const int MinScriptTimeoutMs = 200;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>Words reserved to avoid ambiguity with the launcher's <c>f:</c> / <c>file:</c> / <c>folder:</c> filter prefixes.</summary>
    private static readonly HashSet<string> ReservedTriggers = new(StringComparer.OrdinalIgnoreCase)
    {
        "f", "file", "folder"
    };

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Directory { get; init; }
    public Version Version { get; init; } = new(1, 0, 0);
    public PluginKind Kind { get; init; }
    public int Priority { get; init; }
    internal JsonElement? FileTypes { get; init; }
    internal JsonElement? Tools { get; init; }

    // DLL plugins
    public string? AssemblyFile { get; init; }

    // Script plugins (P0: oneshot only)
    public string? Trigger { get; init; }
    public string Mode { get; init; } = "oneshot";
    public string? Command { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];
    public int TimeoutMs { get; init; } = MaxScriptTimeoutMs;

    public string? AssemblyPath => AssemblyFile is null ? null : Path.Combine(Directory, AssemblyFile);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,15}$", RegexOptions.CultureInvariant)]
    private static partial Regex TriggerPattern();

    public static bool IsValidId(string? id) => !string.IsNullOrEmpty(id) && IdPattern().IsMatch(id);

    /// <summary>
    /// Validates a word trigger (letters/digits, followed by a space when typed) and rejects reserved built-in prefixes.
    /// </summary>
    public static bool IsValidTrigger(string? trigger, out string? error)
    {
        if (string.IsNullOrWhiteSpace(trigger))
        {
            error = "脚本插件必须声明非空 trigger 前缀";
            return false;
        }

        if (!TriggerPattern().IsMatch(trigger))
        {
            error = $"trigger \"{trigger}\" 无效：仅允许 1–16 位字母、数字、- 或 _";
            return false;
        }

        if (ReservedTriggers.Contains(trigger))
        {
            error = $"trigger \"{trigger}\" 与内置前缀冲突";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>
    /// Builds an implicit DLL manifest for <c>plugins/&lt;dir&gt;/&lt;dir&gt;.dll</c> folders that ship without plugin.json.
    /// </summary>
    public static PluginManifest ImplicitDll(string pluginDirectory)
    {
        string dirName = Path.GetFileName(Path.TrimEndingDirectorySeparator(pluginDirectory));
        return new PluginManifest
        {
            Id = dirName,
            Name = dirName,
            Directory = pluginDirectory,
            Kind = PluginKind.Dll,
            AssemblyFile = dirName + ".dll"
        };
    }

    public static PluginManifest Load(string pluginDirectory)
        => Parse(File.ReadAllText(Path.Combine(pluginDirectory, FileName)), pluginDirectory);

    public static PluginManifest Parse(string json, string pluginDirectory)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new PluginManifestException($"plugin.json 语法错误（第 {ex.LineNumber + 1} 行）：{ex.Message}");
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new PluginManifestException("plugin.json 根节点必须是对象");
            }

            string dirName = Path.GetFileName(Path.TrimEndingDirectorySeparator(pluginDirectory));
            string id = GetString(root, "id") ?? dirName;
            if (!IsValidId(id))
            {
                throw new PluginManifestException($"插件 id \"{id}\" 无效：仅允许 1–64 位字母、数字、.、- 或 _");
            }

            string name = GetString(root, "name") ?? id;
            Version version = Version.TryParse(GetString(root, "version"), out Version? parsed) ? parsed : new Version(1, 0, 0);
            int priority = root.TryGetProperty("priority", out JsonElement p) && p.TryGetInt32(out int pv) ? pv : 0;

            string? type = GetString(root, "type");
            string? command = GetString(root, "command");
            PluginKind kind = type?.ToUpperInvariant() switch
            {
                "DLL" => PluginKind.Dll,
                "SCRIPT" => PluginKind.Script,
                "FILETYPES" => PluginKind.FileTypes,
                null => command is null ? PluginKind.Dll : PluginKind.Script,
                _ => throw new PluginManifestException($"未知插件类型 \"{type}\"（可选 dll / script / fileTypes）")
            };

            JsonElement? fileTypes = root.TryGetProperty("fileTypes", out JsonElement rules) ? rules.Clone() : null;
            JsonElement? tools = root.TryGetProperty("tools", out JsonElement definitions) ? definitions.Clone() : null;
            if (kind == PluginKind.FileTypes)
            {
                return new PluginManifest
                {
                    Id = id, Name = name, Directory = pluginDirectory,
                    Version = version, Kind = kind, FileTypes = fileTypes
                };
            }

            if (kind == PluginKind.Dll)
            {
                string assemblyFile = GetString(root, "assembly") ?? dirName + ".dll";
                EnsureInsideDirectory(pluginDirectory, assemblyFile, "assembly");
                return new PluginManifest
                {
                    Id = id,
                    Name = name,
                    Directory = pluginDirectory,
                    Version = version,
                    Priority = priority,
                    Kind = PluginKind.Dll,
                    Tools = tools,
                    FileTypes = fileTypes,
                    AssemblyFile = assemblyFile
                };
            }

            string? trigger = GetString(root, "trigger");
            if (!IsValidTrigger(trigger, out string? triggerError))
            {
                throw new PluginManifestException(triggerError!);
            }

            string mode = GetString(root, "mode") ?? "oneshot";
            if (string.Equals(mode, "persistent", StringComparison.OrdinalIgnoreCase))
            {
                throw new PluginManifestException("persistent 常驻模式规划至 v1.1，当前仅支持 oneshot");
            }

            if (!string.Equals(mode, "oneshot", StringComparison.OrdinalIgnoreCase))
            {
                throw new PluginManifestException($"未知脚本模式 \"{mode}\"（当前仅支持 oneshot）");
            }

            if (string.IsNullOrWhiteSpace(command))
            {
                throw new PluginManifestException("脚本插件必须声明 command（如 \"python\"、\"node\"、\"powershell\"）");
            }

            List<string> args = [];
            if (root.TryGetProperty("args", out JsonElement argsEl))
            {
                if (argsEl.ValueKind != JsonValueKind.Array)
                {
                    throw new PluginManifestException("args 必须是字符串数组");
                }

                foreach (JsonElement a in argsEl.EnumerateArray())
                {
                    if (a.ValueKind != JsonValueKind.String)
                    {
                        throw new PluginManifestException("args 必须是字符串数组");
                    }

                    args.Add(a.GetString()!);
                }
            }

            int timeoutMs = root.TryGetProperty("timeoutMs", out JsonElement t) && t.TryGetInt32(out int tv)
                ? Math.Clamp(tv, MinScriptTimeoutMs, MaxScriptTimeoutMs)
                : MaxScriptTimeoutMs;

            return new PluginManifest
            {
                Id = id,
                Name = name,
                Directory = pluginDirectory,
                Version = version,
                Priority = priority,
                Kind = PluginKind.Script,
                Tools = tools,
                FileTypes = fileTypes,
                Trigger = trigger,
                Mode = "oneshot",
                Command = command,
                Args = args,
                TimeoutMs = timeoutMs
            };
        }
    }

    private static string? GetString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement el))
        {
            return null;
        }

        if (el.ValueKind != JsonValueKind.String)
        {
            throw new PluginManifestException($"字段 \"{name}\" 必须是字符串");
        }

        string? value = el.GetString()?.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static void EnsureInsideDirectory(string pluginDirectory, string relative, string field)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginDirectory)) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(pluginDirectory, relative));
        if (Path.IsPathRooted(relative) || !full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new PluginManifestException($"字段 \"{field}\" 必须是插件目录内的相对路径");
        }
    }
}
