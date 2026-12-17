using SnapFind.Core.Plugins;
using SnapFind.Protocol;

namespace SnapFind.Core.Search;

/// <summary>Shared scoring for the built-in catalog and tools registered by plugins.</summary>
public static class CommonToolMatch
{
    private const int ExactAlias = 2200;
    private const int ExactName = 2100;

    public static bool IsExact(double score) => score is ExactAlias or ExactName;

    public static int Score(CommonToolDefinition tool, string term)
    {
        if (term.Length == 0) return 0;
        int best = ScoreText(tool.Name, term, ExactName);
        foreach (string alias in tool.Aliases)
        {
            best = Math.Max(best, ScoreText(alias, term, ExactAlias));
        }
        return best;
    }

    private static int ScoreText(string candidate, string term, int exactScore)
    {
        if (candidate.Length == 0) return 0;
        if (candidate.Equals(term, StringComparison.OrdinalIgnoreCase)) return exactScore;

        // Prefer shorter matches, in particular cmd over cmda and powershell over powershella.
        // Partial hits compete with files and apps at comparable scores.
        int coverage = 50 * Math.Min(term.Length, candidate.Length) / candidate.Length;
        if (candidate.StartsWith(term, StringComparison.OrdinalIgnoreCase)) return 650 + coverage;
        if (candidate.Contains(term, StringComparison.OrdinalIgnoreCase)) return 450 + coverage;
        return FuzzyMatch.IsMatch(candidate, term) ? 350 + coverage : 0;
    }
}
