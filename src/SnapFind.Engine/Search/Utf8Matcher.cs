using System.Runtime.CompilerServices;
using System.Text;
using SnapFind.Engine.Pinyin;
using SnapFind.Engine.Storage;
using SnapFind.Protocol;

namespace SnapFind.Engine.Search;

/// <summary>
/// Zero-allocation UTF-8 case-folding and Chinese pinyin scorer.
/// </summary>
public static class Utf8Matcher
{
    public static bool TryScore(
        ReadOnlySpan<byte> nameUtf8,
        in FileNode node,
        ReadOnlySpan<FileNode> nodes,
        Utf8NameArena arena,
        PinyinPool pinyinPool,
        ParsedQuery query,
        bool isFilterAll,
        out int score)
    {
        score = 0;

        // 1. Extension filter check (all ext tokens must match end of filename, case-insensitive ASCII).
        foreach (byte[] ext in query.ExtTokensUtf8)
        {
            if (!EndsWithIgnoreAsciiCase(nameUtf8, ext))
            {
                return false;
            }
        }

        int bestTokenScore = query.KeywordTokensUtf8.Length == 0 ? 500 : 0;

        // Only separate keywords opt into ancestor matching. Require a name
        // hit before walking parents so a folder never exposes its entire tree.
        int nameHits = 0;
        for (int i = 0; i < query.KeywordTokensUtf8.Length; i++)
        {
            int tokenScore = ScoreToken(nameUtf8, node.PinyinSlot, pinyinPool, query, i);
            if (tokenScore > 0)
            {
                nameHits++;
                bestTokenScore = Math.Max(bestTokenScore, tokenScore);
            }
        }
        if (nameHits < query.KeywordTokensUtf8.Length)
        {
            if (nameHits == 0 || query.PathSegmentsUtf8.Length != 0) return false;
            for (int i = 0; i < query.KeywordTokensUtf8.Length; i++)
            {
                if (ScoreToken(nameUtf8, node.PinyinSlot, pinyinPool, query, i) > 0) continue;
                int parent = node.ParentSlot;
                int guard = 0;
                while (parent > 0 && guard++ < 128)
                {
                    ref readonly FileNode dir = ref nodes[parent];
                    var dirName = arena.GetSpan(dir.NameOffset, dir.NameLength);
                    if (ScoreToken(dirName, dir.PinyinSlot, pinyinPool, query, i) > 0) break;
                    parent = dir.ParentSlot;
                }
                if (parent <= 0 || guard > 128) return false;
            }
        }

        score = bestTokenScore + Math.Max(0, nameHits - 1) * 1000;
        if (isFilterAll && (node.Flags & EntryFlags.IsDirectory) != 0)
        {
            score += 30;
        }

        return true;
    }

    private static int ScoreToken(ReadOnlySpan<byte> name, int slot, PinyinPool pool, ParsedQuery query, int i)
    {
        byte[] kw = query.KeywordTokensUtf8[i];
        return IsPureAsciiLower(kw)
            ? ScoreKeyword(name, slot, pool, kw, query.KeywordStrings[i])
            : ScoreUnicode(name, query.KeywordStrings[i]);
    }

    private static int ScoreKeyword(ReadOnlySpan<byte> nameUtf8, int pinyinSlot, PinyinPool pinyinPool, ReadOnlySpan<byte> kwLower, string keyword)
    {
        if (nameUtf8.Length >= kwLower.Length)
        {
            // Exact full or stem match (+1000)
            if (EqualsIgnoreAsciiCase(nameUtf8, kwLower))
            {
                return 1000;
            }

            int dotIdx = nameUtf8.LastIndexOf((byte)'.');
            if (dotIdx == kwLower.Length && EqualsIgnoreAsciiCase(nameUtf8.Slice(0, dotIdx), kwLower))
            {
                return 1000;
            }

            // Prefix match (+700)
            if (StartsWithIgnoreAsciiCase(nameUtf8, kwLower))
            {
                return 700;
            }
        }

        // Pinyin prefix / initials prefix (+650) or mid-pinyin (+350)
        int pinyinScore = 0;
        if (pinyinSlot >= 0)
        {
            pinyinScore = ScorePinyin(pinyinPool, pinyinSlot, kwLower);
            if (pinyinScore >= 650)
            {
                return pinyinScore;
            }
        }

        // Reject impossible subsequences before decoding a candidate for word boundaries.
        if (kwLower.Length > nameUtf8.Length) return pinyinScore;

        byte first = kwLower[0];
        byte upper = (uint)(first - 'a') <= 'z' - 'a' ? (byte)(first - 32) : first;
        int start = nameUtf8.IndexOfAny(first, upper);
        if (start < 0 || nameUtf8.Length - start < kwLower.Length) return pinyinScore;
        int next = 0;

        for (int i = start; i < nameUtf8.Length; i++)
        {
            byte b = nameUtf8[i];
            byte lower = ToLowerAscii(b);
            if (lower == kwLower[0] && StartsWithIgnoreAsciiCase(nameUtf8[i..], kwLower)) return 350;
            if (next < kwLower.Length && lower == kwLower[next]) next++;
        }

        if (pinyinScore > 0) return pinyinScore;
        if (next != kwLower.Length) return 0;
        return ScoreDecoded(nameUtf8, keyword);
    }

    private static int ScorePinyin(PinyinPool pool, int slot, ReadOnlySpan<byte> kwLower)
    {
        ReadOnlySpan<byte> init = pool.GetInitials(slot);
        if (init.StartsWith(kwLower)) return 650;

        ReadOnlySpan<byte> full = pool.GetFull(slot);
        if (full.StartsWith(kwLower)) return 650;

        ReadOnlySpan<byte> altInit = pool.GetAltInitials(slot);
        if (!altInit.IsEmpty && altInit.StartsWith(kwLower)) return 650;

        ReadOnlySpan<byte> altFull = pool.GetAltFull(slot);
        if (!altFull.IsEmpty && altFull.StartsWith(kwLower)) return 650;

        if (init.IndexOf(kwLower) >= 0 || full.IndexOf(kwLower) >= 0) return 350;
        if (!altInit.IsEmpty && (altInit.IndexOf(kwLower) >= 0 || altFull.IndexOf(kwLower) >= 0)) return 350;

        return 0;
    }

    public static bool MatchesPathSegments(
        ParsedQuery query,
        ReadOnlySpan<FileNode> nodes,
        int startSlot,
        Utf8NameArena arena,
        PinyinPool pinyin,
        out int leafScore)
    {
        leafScore = 0;
        int segIdx = query.PathSegmentsUtf8.Length - 1;
        // A standalone fragment may end at the result itself or at an ancestor.
        int curSlot = query.MatchLeaf ? startSlot : nodes[startSlot].ParentSlot;
        int guard = 0;

        while (curSlot >= 0 && segIdx >= 0 && guard++ < 128)
        {
            ReadOnlySpan<byte> dirName = arena.GetSpan(nodes[curSlot].NameOffset, nodes[curSlot].NameLength);
            byte[] segment = query.PathSegmentsUtf8[segIdx];
            int match = !query.MatchLeaf
                ? (IndexOfIgnoreAsciiCase(dirName, segment) >= 0 ? 1 : 0)
                : IsPureAsciiLower(segment)
                    ? ScoreKeyword(dirName, -1, pinyin, segment, query.PathSegments[segIdx])
                    : ScoreUnicode(dirName, query.PathSegments[segIdx]);
            if (match > 0)
            {
                if (curSlot == startSlot) leafScore = match;
                segIdx--;
            }

            curSlot = nodes[curSlot].ParentSlot;
        }

        return segIdx < 0;
    }

    public static int[][] ComputeUtf16MatchRanges(string name, IReadOnlyList<string> keywordStrings)
    {
        if (keywordStrings.Count == 0 || string.IsNullOrEmpty(name))
        {
            return [];
        }

        List<int[]> ranges = [];
        foreach (string kw in keywordStrings)
        {
            ranges.AddRange(FuzzyMatch.Find(name, kw));
        }

        ranges.Sort(static (a, b) => a[0].CompareTo(b[0]));
        return [.. ranges];
    }

    private static int ScoreUnicode(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> keyword)
    {
        if (Ascii.IsValid(utf8)) return 0;
        return ScoreDecoded(utf8, keyword);
    }

    private static int ScoreDecoded(ReadOnlySpan<byte> utf8, ReadOnlySpan<char> keyword)
    {
        // A single NTFS component fits in 255 UTF-16 code units. Only decode potential
        // candidates, and use the same character boundaries as the UI highlighter.
        Span<char> buffer = stackalloc char[256];
        ReadOnlySpan<char> name = utf8.Length <= buffer.Length || Encoding.UTF8.GetCharCount(utf8) <= buffer.Length
            ? buffer[..Encoding.UTF8.GetChars(utf8, buffer)]
            : Encoding.UTF8.GetString(utf8);
        int index = name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase);
        if (index == 0)
            return name.Length == keyword.Length || name.LastIndexOf('.') == keyword.Length ? 1000 : 700;
        if (index > 0) return 350;
        return !keyword.Contains(' ') && FuzzyMatch.IsMatch(name, keyword) ? 240 : 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte ToLowerAscii(byte b) => (uint)(b - 'A') <= ('Z' - 'A') ? (byte)(b | 0x20) : b;

    private static bool IsPureAsciiLower(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            if (span[i] >= 0x80) return false;
        }

        return true;
    }

    public static bool EqualsIgnoreAsciiCase(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (ToLowerAscii(a[i]) != ToLowerAscii(b[i])) return false;
        }

        return true;
    }

    public static bool StartsWithIgnoreAsciiCase(ReadOnlySpan<byte> text, ReadOnlySpan<byte> prefix)
    {
        if (prefix.Length > text.Length) return false;
        for (int i = 0; i < prefix.Length; i++)
        {
            if (ToLowerAscii(text[i]) != ToLowerAscii(prefix[i])) return false;
        }

        return true;
    }

    public static bool EndsWithIgnoreAsciiCase(ReadOnlySpan<byte> text, ReadOnlySpan<byte> suffix)
    {
        if (suffix.Length > text.Length) return false;
        int offset = text.Length - suffix.Length;
        for (int i = 0; i < suffix.Length; i++)
        {
            if (ToLowerAscii(text[offset + i]) != ToLowerAscii(suffix[i])) return false;
        }

        return true;
    }

    public static int IndexOfIgnoreAsciiCase(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.IsEmpty) return 0;
        if (needle.Length > haystack.Length) return -1;

        byte first = ToLowerAscii(needle[0]);
        int limit = haystack.Length - needle.Length;

        for (int i = 0; i <= limit; i++)
        {
            if (ToLowerAscii(haystack[i]) != first) continue;

            bool match = true;
            for (int j = 1; j < needle.Length; j++)
            {
                if (ToLowerAscii(haystack[i + j]) != ToLowerAscii(needle[j]))
                {
                    match = false;
                    break;
                }
            }

            if (match) return i;
        }

        return -1;
    }
}
