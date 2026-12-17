using System.Runtime.InteropServices;
using System.Text;
using SnapFind.Engine.Storage;

namespace SnapFind.Engine.Pinyin;

[StructLayout(LayoutKind.Sequential)]
public struct PinyinSlotEntry
{
    public int FullOffset;
    public int InitialsOffset;
    public int AltFullOffset;
    public int AltInitialsOffset;
    public ushort FullLength;
    public ushort InitialsLength;
    public ushort AltFullLength;
    public ushort AltInitialsLength;
}

/// <summary>
/// Unmanaged UTF-8 slab pool storing on-demand CJK full pinyin, initials, and single common polyphone fallback.
/// </summary>
public sealed class PinyinPool
{
    private readonly List<PinyinSlotEntry> _entries = [];
    private readonly Utf8NameArena _arena;

    public PinyinPool()
    {
        _arena = new Utf8NameArena();
    }

    private PinyinPool(Utf8NameArena arena, List<PinyinSlotEntry> entries)
    {
        _arena = arena;
        _entries = entries;
    }

    public int Count => _entries.Count;
    public long AllocatedBytes => _arena.AllocatedBytes + (long)_entries.Capacity * 24;

    private static void AppendBoundary(Span<byte> buffer, ref int length)
    {
        if (length < buffer.Length && (length == 0 || buffer[length - 1] != 0))
            buffer[length++] = 0;
    }

    public int TryBuildAndAdd(ReadOnlySpan<byte> utf8Name)
    {
        if (!ContainsCjk(utf8Name))
        {
            return -1;
        }

        // Convert UTF-8 bytes to stack/pool chars once to iterate Unicode runes cleanly.
        int maxChars = Encoding.UTF8.GetCharCount(utf8Name);
        Span<char> chars = maxChars <= 256 ? stackalloc char[maxChars] : new char[maxChars];
        int charCount = Encoding.UTF8.GetChars(utf8Name, chars);

        Span<byte> fullBuf = stackalloc byte[Math.Min(1024, charCount * 7 + 16)];
        Span<byte> initBuf = stackalloc byte[Math.Min(256, charCount + 4)];
        Span<byte> altFullBuf = stackalloc byte[Math.Min(1024, charCount * 7 + 16)];
        Span<byte> altInitBuf = stackalloc byte[Math.Min(256, charCount + 4)];

        int fullLen = 0;
        int initLen = 0;
        int altFullLen = 0;
        int altInitLen = 0;
        bool hasPolyphone = false;

        for (int i = 0; i < charCount; i++)
        {
            char c = chars[i];
            if (c >= PinyinTableData.CjkStart && c <= PinyinTableData.CjkEnd)
            {
                ushort primaryId = PinyinTableData.PrimarySyllableIndex[c - PinyinTableData.CjkStart];
                if (primaryId == 0)
                {
                    continue;
                }

                byte[] primarySyl = PinyinTableData.SyllablesUtf8[primaryId];
                byte[] altSyl = primarySyl;

                int polyIdx = Array.BinarySearch(PinyinTableData.PolyphoneCodePoints, (ushort)c);
                if (polyIdx >= 0)
                {
                    altSyl = PinyinTableData.SyllablesUtf8[PinyinTableData.PolyphoneAltSyllables[polyIdx]];
                    hasPolyphone = true;
                }

                if (fullLen + primarySyl.Length <= fullBuf.Length && initLen + 1 <= initBuf.Length)
                {
                    primarySyl.CopyTo(fullBuf.Slice(fullLen));
                    fullLen += primarySyl.Length;
                    initBuf[initLen++] = primarySyl[0];
                }

                if (altFullLen + altSyl.Length <= altFullBuf.Length && altInitLen + 1 <= altInitBuf.Length)
                {
                    altSyl.CopyTo(altFullBuf.Slice(altFullLen));
                    altFullLen += altSyl.Length;
                    altInitBuf[altInitLen++] = altSyl[0];
                }
            }
            else
            {
                // Keep one separator between Chinese runs. Latin words are matched
                // against the original filename and must not join pinyin syllables.
                AppendBoundary(fullBuf, ref fullLen);
                AppendBoundary(initBuf, ref initLen);
                AppendBoundary(altFullBuf, ref altFullLen);
                AppendBoundary(altInitBuf, ref altInitLen);
            }
        }
        if (fullLen == 0)
        {
            return -1;
        }

        PinyinSlotEntry entry = default;
        entry.FullOffset = _arena.Append(fullBuf.Slice(0, fullLen), out entry.FullLength);
        entry.InitialsOffset = _arena.Append(initBuf.Slice(0, initLen), out entry.InitialsLength);

        if (hasPolyphone && altFullLen > 0)
        {
            entry.AltFullOffset = _arena.Append(altFullBuf.Slice(0, altFullLen), out entry.AltFullLength);
            entry.AltInitialsOffset = _arena.Append(altInitBuf.Slice(0, altInitLen), out entry.AltInitialsLength);
        }

        int slot = _entries.Count;
        _entries.Add(entry);
        return slot;
    }

    public ReadOnlySpan<byte> GetFull(int slot) => _arena.GetSpan(_entries[slot].FullOffset, _entries[slot].FullLength);
    public ReadOnlySpan<byte> GetInitials(int slot) => _arena.GetSpan(_entries[slot].InitialsOffset, _entries[slot].InitialsLength);
    public ReadOnlySpan<byte> GetAltFull(int slot) => _arena.GetSpan(_entries[slot].AltFullOffset, _entries[slot].AltFullLength);
    public ReadOnlySpan<byte> GetAltInitials(int slot) => _arena.GetSpan(_entries[slot].AltInitialsOffset, _entries[slot].AltInitialsLength);

    public static bool ContainsCjk(ReadOnlySpan<byte> utf8)
    {
        // UTF-8 CJK Unified Ideographs (U+4E00..U+9FFF) are 3-byte sequences starting with 0xE4..0xE9.
        for (int i = 0; i < utf8.Length; i++)
        {
            byte b = utf8[i];
            if (b >= 0xE4 && b <= 0xE9)
            {
                return true;
            }
        }

        return false;
    }

    public void WriteTo(BinaryWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(_entries.Count);
        Span<PinyinSlotEntry> span = CollectionsMarshal.AsSpan(_entries);
        writer.Write(MemoryMarshal.AsBytes(span));
        _arena.WriteTo(writer);
    }

    public static PinyinPool ReadFrom(BinaryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        int count = reader.ReadInt32();
        if (count < 0 || count > 20_000_000)
        {
            throw new InvalidDataException($"Invalid PinyinPool count: {count}.");
        }

        var entries = new List<PinyinSlotEntry>(count);
        CollectionsMarshal.SetCount(entries, count);
        Span<byte> bytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(entries));
        int read = 0;
        while (read < bytes.Length)
        {
            int n = reader.Read(bytes.Slice(read));
            if (n == 0)
            {
                throw new EndOfStreamException("Unexpected EOF reading PinyinPool entries.");
            }

            read += n;
        }

        Utf8NameArena arena = Utf8NameArena.ReadFrom(reader);
        return new PinyinPool(arena, entries);
    }
}
