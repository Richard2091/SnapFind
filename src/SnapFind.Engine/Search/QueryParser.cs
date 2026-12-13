using System.Text;

namespace SnapFind.Engine.Search;

public sealed record ParsedQuery(
    string RawQuery,
    byte[][] KeywordTokensUtf8,
    string[] KeywordStrings,
    byte[][] PathSegmentsUtf8,
    byte[][] ExtTokensUtf8)
{
    public bool IsEmpty => KeywordTokensUtf8.Length == 0 && PathSegmentsUtf8.Length == 0 && ExtTokensUtf8.Length == 0;
}

public static class QueryParser
{
    public static ParsedQuery Parse(string rawQuery)
    {
        if (string.IsNullOrWhiteSpace(rawQuery))
        {
            return new ParsedQuery(string.Empty, [], [], [], []);
        }

        List<string> rawTokens = Tokenize(rawQuery);
        List<byte[]> keywords = [];
        List<string> keywordStrings = [];
        List<byte[]> pathSegments = [];
        List<byte[]> extTokens = [];

        foreach (string token in rawTokens)
        {
            if (token.Length == 0)
            {
                continue;
            }

            if (token.Contains('\\') || token.Contains('/'))
            {
                string[] segs = token.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
                foreach (string seg in segs)
                {
                    pathSegments.Add(Encoding.UTF8.GetBytes(seg.ToLowerInvariant()));
                }
            }
            else if (token.StartsWith('.') && token.Length is >= 2 and <= 8)
            {
                extTokens.Add(Encoding.UTF8.GetBytes(token.ToLowerInvariant()));
            }
            else
            {
                string lower = token.ToLowerInvariant();
                keywords.Add(Encoding.UTF8.GetBytes(lower));
                keywordStrings.Add(lower);
            }
        }

        return new ParsedQuery(
            rawQuery.Trim(),
            [.. keywords],
            [.. keywordStrings],
            [.. pathSegments],
            [.. extTokens]);
    }

    private static List<string> Tokenize(string input)
    {
        List<string> tokens = [];
        int i = 0;
        while (i < input.Length)
        {
            while (i < input.Length && char.IsWhiteSpace(input[i])) i++;
            if (i >= input.Length) break;

            if (input[i] == '"')
            {
                i++;
                int start = i;
                while (i < input.Length && input[i] != '"') i++;
                if (i > start)
                {
                    tokens.Add(input[start..i]);
                }

                if (i < input.Length && input[i] == '"') i++;
            }
            else
            {
                int start = i;
                while (i < input.Length && !char.IsWhiteSpace(input[i])) i++;
                tokens.Add(input[start..i]);
            }
        }

        return tokens;
    }
}
