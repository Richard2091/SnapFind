using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using SnapFind.Protocol;

namespace SnapFind.App.Services;

/// <summary>Elevate only the single HKLM update. The main window and plugins stay unelevated.</summary>
internal static class MachineExclusionEditor
{
    public const string Switch = "--set-index-exclusions";

    public static int Apply(string payload)
    {
        try
        {
            if (payload is "external-on" or "external-off")
            {
                RemovablePolicy.Enabled = payload == "external-on";
                return 0;
            }
            MachineExclusions.Save(Encoding.UTF8.GetString(Convert.FromBase64String(payload)));
            return 0;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or
            IOException or FormatException or ArgumentException or System.Text.Json.JsonException)
        {
            return 1;
        }
    }

    public static async Task<string?> SaveAsync(IReadOnlyList<FileRule> rules)
    {
        var normalized = new FileRule[rules.Count];
        for (int i = 0; i < rules.Count; i++)
        {
            if (!rules[i].TryNormalize(out normalized[i])) return "请检查目录路径或正则表达式。";
        }

        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(MachineExclusions.Serialize(normalized)));
        if (payload.Length > 30000) return "排除规则过长，请精简后重试。";
        return await SavePolicyAsync(payload, () => MachineExclusions.Current.SequenceEqual(normalized)).ConfigureAwait(true);
    }

    public static Task<string?> SetExternalAsync(bool enabled) =>
        SavePolicyAsync(enabled ? "external-on" : "external-off", () => RemovablePolicy.Enabled == enabled);

    private static async Task<string?> SavePolicyAsync(string payload, Func<bool> verify)
    {
        string? executable = Environment.ProcessPath;
        if (executable is null || !Path.GetFileName(executable).Equals("SnapFind.App.exe", StringComparison.OrdinalIgnoreCase))
            return "请从 SnapFind.App.exe 启动后修改共享索引。";

        try
        {
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { Switch, payload }
            };
            using Process? helper = Process.Start(start);
            if (helper is null) return "无法启动共享索引设置程序。";
            await helper.WaitForExitAsync().ConfigureAwait(true);
            MachineExclusions.Reload();
            return helper.ExitCode == 0 && verify()
                ? null : "未能保存共享索引规则，请检查管理员权限。";
        }
        catch (Win32Exception ex)
        {
            return ex.NativeErrorCode == 1223 ? "已取消授权，共享索引规则未更改。" : $"无法更改共享索引规则。{ex.Message}";
        }
    }
}
