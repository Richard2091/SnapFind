using System.Runtime.Versioning;
using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SnapFind.Protocol;

/// <summary>One machine policy for the service, standalone indexers and local history.</summary>
public static class MachineExclusions
{
    private const string KeyPath = @"SOFTWARE\SnapFind";
    private const string ValueName = "IndexExclusions";
    private static readonly Lock Gate = new();
    private static long _nextRead;
    private static Snapshot _snapshot = new("", []);

    private sealed class Snapshot(string text, FileRule[] rules)
    {
        public string Text { get; } = text;
        public System.Collections.ObjectModel.ReadOnlyCollection<FileRule> Rules { get; } = Array.AsReadOnly(rules);
        public Regex[] Names { get; } = rules.Where(r => r.IsRegex).Select(r => r.CreateRegex()).ToArray();
    }

    public static IReadOnlyList<FileRule> Current => Read().Rules;

    public static bool IsExcluded(string fullPath)
    {
        Snapshot snapshot = Read();
        if (snapshot.Rules.Count == 0) return false;
        string path = fullPath.Replace('/', '\\');
        foreach (FileRule rule in snapshot.Rules)
        {
            if (rule.IsRegex || !path.StartsWith(rule.Pattern, StringComparison.OrdinalIgnoreCase)) continue;
            if (path.Length == rule.Pattern.Length || rule.Pattern.EndsWith('\\') || path[rule.Pattern.Length] == '\\')
                return true;
        }

        if (snapshot.Names.Length != 0 && path.Length > 3)
        {
            ReadOnlySpan<char> relative = path.AsSpan(3);
            foreach (Range segment in relative.Split('\\'))
            {
                if (relative[segment].IsEmpty) continue;
                foreach (Regex regex in snapshot.Names)
                    if (regex.IsMatch(relative[segment])) return true;
            }
        }

        return false;
    }

    private static Snapshot Read()
    {
        if (!OperatingSystem.IsWindows() || Environment.TickCount64 < Volatile.Read(ref _nextRead))
            return Volatile.Read(ref _snapshot);

        lock (Gate)
        {
            if (Environment.TickCount64 < _nextRead) return _snapshot;
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = root.OpenSubKey(KeyPath);
                string text = key?.GetValue(ValueName) as string ?? "";
                if (_snapshot.Text != text)
                {
                    FileRule[] rules = text.Length == 0 ? [] : Parse(text);
                    Volatile.Write(ref _snapshot, new Snapshot(text, rules));
                }
            }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException or JsonException)
            {
                // Keep the last valid policy if the key is temporarily inaccessible or malformed.
            }

            Volatile.Write(ref _nextRead, Environment.TickCount64 + 1000);
            return _snapshot;
        }
    }

    public static void Reload() => Volatile.Write(ref _nextRead, 0);

    public static string Serialize(IReadOnlyList<FileRule> rules)
        => JsonSerializer.Serialize(rules.ToArray(), SnapFindJsonContext.Default.FileRuleArray);

    // Store expanded absolute paths. The service account must never expand a user's %USERPROFILE%.
    public static FileRule[] Parse(string text)
    {
        FileRule[]? rules = JsonSerializer.Deserialize(text, SnapFindJsonContext.Default.FileRuleArray);
        if (rules is null || rules.Any(r => r is null || !r.TryNormalize(out FileRule normalized) || normalized != r))
            throw new JsonException("无效的共享索引排除规则");
        return rules;
    }

    [SupportedOSPlatform("windows")]
    public static void Save(string text)
    {
        _ = Parse(text);
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.CreateSubKey(KeyPath);
        key.SetValue(ValueName, text, RegistryValueKind.String);
        Reload();
    }
}
