namespace SnapFind.Core.Plugins;

/// <summary>
/// Prefix-trigger matching shared by the orchestrator and script hosts.
/// Word triggers (<c>gh</c>) require a whitespace separator (<c>gh snapfind</c>) so typing a file name
/// that merely starts with the same letters never launches an external interpreter.
/// Symbol triggers (<c>=</c>, <c>&gt;</c>) match as plain prefixes.
/// </summary>
public static class PluginTriggerMatcher
{
    public static bool TryMatch(
        IReadOnlyList<string> triggers,
        string rawQuery,
        out string matchedTrigger,
        out string remainder)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        string text = rawQuery.TrimStart();

        foreach (string trigger in triggers)
        {
            if (string.IsNullOrEmpty(trigger) || !text.StartsWith(trigger, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            bool isWordTrigger = char.IsLetterOrDigit(trigger[^1]);
            if (isWordTrigger)
            {
                if (text.Length == trigger.Length || !char.IsWhiteSpace(text[trigger.Length]))
                {
                    continue;
                }
            }

            matchedTrigger = trigger;
            remainder = text[trigger.Length..].Trim();
            return true;
        }

        matchedTrigger = string.Empty;
        remainder = string.Empty;
        return false;
    }
}
