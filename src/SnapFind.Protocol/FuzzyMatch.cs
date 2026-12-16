namespace SnapFind.Protocol;

/// <summary>Case-insensitive name search. Ranges use UTF-16 offsets and exclusive ends.</summary>
public static class FuzzyMatch
{
    public static bool IsMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> query) => Match(text, query, null);

    public static int[][] Find(string text, string query)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(query);
        if (query.Length == 0 || query.Length > text.Length) return [];
        int exact = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (exact >= 0) return [[exact, exact + query.Length]];

        List<int[]> ranges = [];
        return Match(text, query, ranges) ? [.. ranges] : [];
    }

    private static bool Match(ReadOnlySpan<char> text, ReadOnlySpan<char> query, List<int[]>? ranges)
    {
        if (query.IsEmpty || query.Length > text.Length) return false;
        int cursor = 0;
        for (int i = 0; i < query.Length;)
        {
            int length = i + 1 < query.Length && char.IsSurrogatePair(query[i], query[i + 1]) ? 2 : 1;
            int offset = text[cursor..].IndexOf(query.Slice(i, length), StringComparison.OrdinalIgnoreCase);
            if (offset < 0) return false;
            cursor += offset;
            if (ranges is not null)
            {
                if (offset == 0 && ranges.Count > 0) ranges[^1][1] += length;
                else ranges.Add([cursor, cursor + length]);
            }

            cursor += length;
            i += length;
        }

        return true;
    }
}
