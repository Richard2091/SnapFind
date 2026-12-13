namespace SnapFind.Engine.Storage;

/// <summary>
/// Segmented 4 MB UTF-8 byte arena ensuring every entry sits contiguously inside a single slab for zero-copy Span reads.
/// </summary>
public sealed class Utf8NameArena
{
    public const int SlabShift = 22; // 4 MB
    public const int SlabSize = 1 << SlabShift;
    public const int SlabMask = SlabSize - 1;

    private readonly List<byte[]> _slabs = [];
    private int _currentSlabOffset;
    private long _totalUsedBytes;

    public Utf8NameArena()
    {
        _slabs.Add(new byte[SlabSize]);
    }

    public long AllocatedBytes => (long)_slabs.Count * SlabSize;
    public long UsedBytes => _totalUsedBytes;

    public int Append(ReadOnlySpan<byte> utf8Bytes, out ushort byteLength)
    {
        if (utf8Bytes.Length > ushort.MaxValue)
        {
            throw new ArgumentException($"UTF-8 entry exceeds {ushort.MaxValue} bytes.", nameof(utf8Bytes));
        }

        byteLength = (ushort)utf8Bytes.Length;
        if (byteLength == 0)
        {
            return 0;
        }

        int slabIndex = _slabs.Count - 1;
        if (_currentSlabOffset + byteLength > SlabSize)
        {
            _slabs.Add(new byte[SlabSize]);
            slabIndex++;
            _currentSlabOffset = 0;
        }

        byte[] slab = _slabs[slabIndex];
        utf8Bytes.CopyTo(slab.AsSpan(_currentSlabOffset, byteLength));
        int logicalOffset = (slabIndex << SlabShift) | _currentSlabOffset;
        _currentSlabOffset += byteLength;
        _totalUsedBytes += byteLength;
        return logicalOffset;
    }

    public ReadOnlySpan<byte> GetSpan(int offset, ushort length)
    {
        if (length == 0)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        int slabIndex = offset >>> SlabShift;
        int inSlab = offset & SlabMask;
        return _slabs[slabIndex].AsSpan(inSlab, length);
    }

    public void WriteTo(BinaryWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.Write(_slabs.Count);
        writer.Write(_currentSlabOffset);
        writer.Write(_totalUsedBytes);

        for (int i = 0; i < _slabs.Count; i++)
        {
            int validLen = i == _slabs.Count - 1 ? _currentSlabOffset : SlabSize;
            writer.Write(validLen);
            writer.Write(_slabs[i], 0, validLen);
        }
    }

    public static Utf8NameArena ReadFrom(BinaryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        int slabCount = reader.ReadInt32();
        if (slabCount <= 0 || slabCount > 1024)
        {
            throw new InvalidDataException($"Invalid arena slab count: {slabCount}.");
        }

        var arena = new Utf8NameArena();
        arena._slabs.Clear();
        arena._currentSlabOffset = reader.ReadInt32();
        arena._totalUsedBytes = reader.ReadInt64();

        for (int i = 0; i < slabCount; i++)
        {
            int validLen = reader.ReadInt32();
            if (validLen < 0 || validLen > SlabSize)
            {
                throw new InvalidDataException($"Invalid slab byte length: {validLen}.");
            }

            byte[] slab = new byte[SlabSize];
            int read = 0;
            while (read < validLen)
            {
                int n = reader.Read(slab, read, validLen - read);
                if (n == 0)
                {
                    throw new EndOfStreamException("Unexpected EOF reading Utf8NameArena slab.");
                }

                read += n;
            }

            arena._slabs.Add(slab);
        }

        return arena;
    }
}
