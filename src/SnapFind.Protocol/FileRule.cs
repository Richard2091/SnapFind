using System.Buffers;
using System.Text.RegularExpressions;

namespace SnapFind.Protocol;

/// <summary>A directory tree or a name expression, shared by ranking and machine-wide exclusions.</summary>
public sealed record FileRule(string Pattern, bool IsRegex = false)
{
    private static readonly SearchValues<char> InvalidPathChars = SearchValues.Create("<>:\"|?*");

    public Regex CreateRegex() => new(Pattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public bool TryNormalize(out FileRule normalized)
    {
        normalized = this;
        if (string.IsNullOrWhiteSpace(Pattern) || Pattern.Contains('\0')) return false;
        try
        {
            if (IsRegex)
            {
                if (Pattern.Length > 512) return false;
                _ = CreateRegex();
                return true;
            }

            string path = Environment.ExpandEnvironmentVariables(Pattern.Trim()).Replace('/', '\\');
            if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.AsSpan(3).ContainsAny(InvalidPathChars) || !Path.IsPathFullyQualified(path))
            {
                return false;
            }

            normalized = new FileRule(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }
}
