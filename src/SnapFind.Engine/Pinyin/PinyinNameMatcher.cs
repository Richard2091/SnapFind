namespace SnapFind.Engine.Pinyin;

public enum PinyinMatchKind
{
    None = 0,

    /// <summary>The query matches a run of characters in the middle of the name.</summary>
    Contains = 1,

    /// <summary>The query matches starting from the first character of the name.</summary>
    Prefix = 2,
}

/// <summary>
/// Per-character pinyin matcher for short display names (applications, favorites, menu entries).
/// Every Chinese character can be typed as its full syllable or any prefix of it (both readings of
/// common polyphones are accepted independently), so "weixin", "wx", "wxin" and "weix" all hit "微信".
/// ASCII letters/digits in the name must be typed literally; whitespace and punctuation are ignored.
/// </summary>
public sealed class PinyinNameMatcher
{
    // Candidate spellings per matchable unit (lowercase ASCII). Empty array = unit cannot be typed (e.g. rare CJK).
    private readonly string[][] _units;

    private PinyinNameMatcher(string[][] units)
    {
        _units = units;
    }

    /// <summary>Returns a matcher when <paramref name="name"/> contains Chinese characters with known pinyin; otherwise null.</summary>
    public static PinyinNameMatcher? TryCreate(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        List<string[]> units = new(name.Length);
        bool hasPinyin = false;

        foreach (char c in name)
        {
            if (c >= PinyinTableData.CjkStart && c <= PinyinTableData.CjkEnd)
            {
                ushort primaryId = PinyinTableData.PrimarySyllableIndex[c - PinyinTableData.CjkStart];
                if (primaryId == 0)
                {
                    units.Add([]);
                    continue;
                }

                string primary = SyllableText[primaryId];
                int polyIdx = Array.BinarySearch(PinyinTableData.PolyphoneCodePoints, (ushort)c);
                string? alt = polyIdx >= 0 ? SyllableText[PinyinTableData.PolyphoneAltSyllables[polyIdx]] : null;

                units.Add(alt is null || alt.Length == 0 || alt == primary ? [primary] : [primary, alt]);
                hasPinyin = true;
            }
            else if (char.IsAsciiLetterOrDigit(c))
            {
                units.Add([AsciiCharText[char.ToLowerInvariant(c)]]);
            }
            else if (char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c))
            {
                // Separators are transparent: "微信 (测试)" still matches "weixince".
            }
            else
            {
                // Other letters (Kana, Hangul, CJK extensions, full-width forms) break the typed run.
                units.Add([]);
            }
        }

        return hasPinyin ? new PinyinNameMatcher([.. units]) : null;
    }

    public PinyinMatchKind Match(string? query)
    {
        if (!TryNormalizeQuery(query, out string q))
        {
            return PinyinMatchKind.None;
        }

        if (MatchFrom(q, 0))
        {
            return PinyinMatchKind.Prefix;
        }

        for (int start = 1; start < _units.Length; start++)
        {
            if (MatchFrom(q, start))
            {
                return PinyinMatchKind.Contains;
            }
        }

        return PinyinMatchKind.None;
    }

    private bool MatchFrom(string q, int startUnit)
    {
        int unitCount = _units.Length;
        int qLen = q.Length;
        if (startUnit >= unitCount)
        {
            return false;
        }

        // reach[u * (qLen + 1) + p]: units [startUnit, u) consumed exactly p query chars.
        int stride = qLen + 1;
        Span<bool> reach = (unitCount + 1) * stride <= 1024
            ? stackalloc bool[(unitCount + 1) * stride]
            : new bool[(unitCount + 1) * stride];

        reach[startUnit * stride] = true;

        for (int u = startUnit; u < unitCount; u++)
        {
            bool anyReached = false;
            for (int p = 0; p < qLen; p++)
            {
                if (!reach[u * stride + p])
                {
                    continue;
                }

                anyReached = true;
                foreach (string candidate in _units[u])
                {
                    int maxK = Math.Min(candidate.Length, qLen - p);
                    for (int k = 0; k < maxK; k++)
                    {
                        if (candidate[k] != q[p + k])
                        {
                            break;
                        }

                        if (p + k + 1 == qLen)
                        {
                            return true;
                        }

                        reach[(u + 1) * stride + p + k + 1] = true;
                    }
                }
            }

            if (!anyReached)
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryNormalizeQuery(string? query, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        Span<char> buf = query.Length <= 256 ? stackalloc char[query.Length] : new char[query.Length];
        int len = 0;
        foreach (char c in query)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                buf[len++] = char.ToLowerInvariant(c);
            }
            else if (c is ' ' or '\'' or '-' or '_' or '.')
            {
                // Allow "wei xin" / "wei'xin" (IME-style syllable separators).
            }
            else
            {
                // Non-ASCII queries (e.g. "微信") are handled by literal matching, not pinyin.
                return false;
            }
        }

        if (len == 0)
        {
            return false;
        }

        normalized = new string(buf[..len]);
        return true;
    }

    private static readonly string[] SyllableText =
        [.. PinyinTableData.SyllablesUtf8.Select(static b => System.Text.Encoding.ASCII.GetString(b))];

    private static readonly string[] AsciiCharText =
        [.. Enumerable.Range(0, 128).Select(static i => ((char)i).ToString())];
}
