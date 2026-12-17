namespace SnapFind.Protocol;

/// <summary>Case-insensitive name search. Ranges use UTF-16 offsets and exclusive ends.</summary>
public static class FuzzyMatch
{
    public static bool IsMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> query) => Match(text, query, null);

    public static int[][] Find(string text, string query)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(query);
        List<int[]> ranges = [];
        if (!Match(text, query, ranges)) return [];
        ranges.Sort(static (a, b) => a[0].CompareTo(b[0]));
        return [.. ranges];
    }

    public static bool IsWordStart(ReadOnlySpan<char> text, int index)
    {
        if (index == 0) return true;
        char current = text[index], previous = text[index - 1];
        if (char.IsSurrogatePair(previous, current)) return false;
        if (!char.IsLetterOrDigit(current) || !char.IsLetterOrDigit(previous)) return true;
        if (IsHan(current) != IsHan(previous)) return true;
        return char.IsUpper(current) && (char.IsLower(previous) ||
            (char.IsUpper(previous) && index + 1 < text.Length && char.IsLower(text[index + 1])));
    }

    private static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    private static bool Match(ReadOnlySpan<char> text, ReadOnlySpan<char> query, List<int[]>? ranges)
    {
        query = query.Trim();
        if (query.IsEmpty) return false;
        foreach (Range range in query.Split(' '))
        {
            ReadOnlySpan<char> term = query[range];
            if (!term.IsEmpty && !MatchTerm(text, term, ranges)) return false;
        }
        return true;
    }

    private static bool MatchTerm(ReadOnlySpan<char> text, ReadOnlySpan<char> term, List<int[]>? ranges)
    {
        if (term.Length > text.Length) return false;
        int exact = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (exact >= 0)
        {
            ranges?.Add([exact, exact + term.Length]);
            return true;
        }

        int initialCount = ranges?.Count ?? 0;
        int next = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (next > 0 && IsWordStart(text, i))
            {
                next = 0;
                if (ranges != null) ranges.RemoveRange(initialCount, ranges.Count - initialCount);
            }
            int length = next + 1 < term.Length && char.IsSurrogatePair(term[next], term[next + 1]) ? 2 : 1;
            if (!text[i..].StartsWith(term.Slice(next, length), StringComparison.OrdinalIgnoreCase)) continue;
            if (ranges != null)
            {
                if (ranges.Count > initialCount && ranges[^1][1] == i) ranges[^1][1] += length;
                else ranges.Add([i, i + length]);
            }
            next += length;
            if (next == term.Length) return true;
            i += length - 1;
        }
        return false;
    }
}
