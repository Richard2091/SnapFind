using System.Runtime.CompilerServices;
using SnapFind.Engine.Pinyin;
using SnapFind.Engine.Storage;

namespace SnapFind.Engine.Search;

/// <summary>
/// Zero-allocation UTF-8 case-folding and Chinese pinyin scorer.
/// </summary>
public static class Utf8Matcher
{
    public static bool TryScore(
        ReadOnlySpan<byte> nameUtf8,
        in FileNode node,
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

        // 2. Keyword tokens (every keyword token must match either name or pinyin).
        foreach (byte[] kw in query.KeywordTokensUtf8)
        {
            int tokenScore = ScoreKeyword(nameUtf8, node.PinyinSlot, pinyinPool, kw);
            if (tokenScore <= 0)
            {
                return false;
            }

            if (tokenScore > bestTokenScore)
            {
                bestTokenScore = tokenScore;
            }
        }

        score = bestTokenScore;
        if (isFilterAll && (node.Flags & EntryFlags.IsDirectory) != 0)
        {
            score += 30;
        }

        if ((node.Flags & EntryFlags.IsHiddenOrSystem) != 0)
        {
            score -= 200;
        }

        return true;
    }

    private static int ScoreKeyword(ReadOnlySpan<byte> nameUtf8, int pinyinSlot, PinyinPool pinyinPool, ReadOnlySpan<byte> kwLower)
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
        if (pinyinSlot >= 0 && IsPureAsciiLower(kwLower))
        {
            pinyinScore = ScorePinyin(pinyinPool, pinyinSlot, kwLower);
            if (pinyinScore >= 650)
            {
                return pinyinScore;
            }
        }

        // CamelCase / word-boundary acronym match (+500)
        if (MatchesWordBoundary(nameUtf8, kwLower))
        {
            return 500;
        }

        // Continuous substring match (+350)
        if (IndexOfIgnoreAsciiCase(nameUtf8, kwLower) >= 0)
        {
            return 350;
        }

        return pinyinScore;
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
        IReadOnlyList<byte[]> pathSegmentsUtf8,
        ReadOnlySpan<FileNode> nodes,
        int startSlot,
        Utf8NameArena arena)
    {
        if (pathSegmentsUtf8.Count == 0)
        {
            return true;
        }

        // Match path segments from deepest parent upwards in reverse order.
        int segIdx = pathSegmentsUtf8.Count - 1;
        int curSlot = nodes[startSlot].ParentSlot;
        int guard = 0;

        while (curSlot >= 0 && segIdx >= 0 && guard++ < 128)
        {
            ReadOnlySpan<byte> dirName = arena.GetSpan(nodes[curSlot].NameOffset, nodes[curSlot].NameLength);
            if (IndexOfIgnoreAsciiCase(dirName, pathSegmentsUtf8[segIdx]) >= 0)
            {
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
            int idx = name.IndexOf(kw, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                ranges.Add([idx, idx + kw.Length]);
            }
        }

        return [.. ranges];
    }

    private static bool MatchesWordBoundary(ReadOnlySpan<byte> nameUtf8, ReadOnlySpan<byte> kwLower)
    {
        if (kwLower.Length < 2 || kwLower.Length > nameUtf8.Length)
        {
            return false;
        }

        int ki = 0;
        for (int i = 0; i < nameUtf8.Length && ki < kwLower.Length; i++)
        {
            byte b = nameUtf8[i];
            if (b >= 0x80) continue;

            bool isBoundary = i == 0 ||
                              (b >= 'A' && b <= 'Z') ||
                              nameUtf8[i - 1] is (byte)'_' or (byte)'-' or (byte)'.' or (byte)' ';

            if (isBoundary && ToLowerAscii(b) == kwLower[ki])
            {
                ki++;
            }
        }

        return ki == kwLower.Length;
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
