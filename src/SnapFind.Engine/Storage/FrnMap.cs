using System.Numerics;
using System.Runtime.CompilerServices;

namespace SnapFind.Engine.Storage;

/// <summary>
/// Compact open-addressed ulong-to-int hash map with backward-shift deletion and zero GC references.
/// Uses key == ulong.MaxValue as empty sentinel (unreachable for NTFS 64-bit FRNs).
/// </summary>
public sealed class FrnMap
{
    private const ulong EmptyKey = ulong.MaxValue;

    private ulong[] _keys;
    private int[] _values;
    private int _mask;
    private int _count;
    private int _resizeThreshold;

    public FrnMap(int initialCapacity = 1024)
    {
        int cap = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, initialCapacity));
        _keys = new ulong[cap];
        Array.Fill(_keys, EmptyKey);
        _values = new int[cap];
        _mask = cap - 1;
        _resizeThreshold = (int)(cap * 0.70);
    }

    public int Count => _count;

    public void Set(ulong frn, int slot)
    {
        if (frn == EmptyKey)
        {
            throw new ArgumentOutOfRangeException(nameof(frn), "Sentinel FRN value is reserved.");
        }

        if (_count >= _resizeThreshold)
        {
            Resize(_keys.Length * 2);
        }

        int idx = HashIndex(frn, _mask);
        while (true)
        {
            ulong k = _keys[idx];
            if (k == EmptyKey)
            {
                _keys[idx] = frn;
                _values[idx] = slot;
                _count++;
                return;
            }

            if (k == frn)
            {
                _values[idx] = slot;
                return;
            }

            idx = (idx + 1) & _mask;
        }
    }

    public bool TryGetValue(ulong frn, out int slot)
    {
        if (frn == EmptyKey)
        {
            slot = -1;
            return false;
        }

        int idx = HashIndex(frn, _mask);
        while (true)
        {
            ulong k = _keys[idx];
            if (k == frn)
            {
                slot = _values[idx];
                return true;
            }

            if (k == EmptyKey)
            {
                slot = -1;
                return false;
            }

            idx = (idx + 1) & _mask;
        }
    }

    public bool Remove(ulong frn)
    {
        if (frn == EmptyKey)
        {
            return false;
        }

        int idx = HashIndex(frn, _mask);
        while (true)
        {
            ulong k = _keys[idx];
            if (k == EmptyKey)
            {
                return false;
            }

            if (k == frn)
            {
                break;
            }

            idx = (idx + 1) & _mask;
        }

        // Backward-shift deletion avoids tombstones and preserves probe chains.
        int hole = idx;
        int cur = (hole + 1) & _mask;
        while (_keys[cur] != EmptyKey)
        {
            int ideal = HashIndex(_keys[cur], _mask);
            int distFromIdealToCur = (cur - ideal) & _mask;
            int distFromIdealToHole = (hole - ideal) & _mask;
            if (distFromIdealToHole < distFromIdealToCur)
            {
                _keys[hole] = _keys[cur];
                _values[hole] = _values[cur];
                hole = cur;
            }

            cur = (cur + 1) & _mask;
        }

        _keys[hole] = EmptyKey;
        _values[hole] = 0;
        _count--;
        return true;
    }

    private void Resize(int newCapacity)
    {
        ulong[] oldKeys = _keys;
        int[] oldValues = _values;

        _keys = new ulong[newCapacity];
        Array.Fill(_keys, EmptyKey);
        _values = new int[newCapacity];
        _mask = newCapacity - 1;
        _resizeThreshold = (int)(newCapacity * 0.70);
        _count = 0;

        for (int i = 0; i < oldKeys.Length; i++)
        {
            if (oldKeys[i] != EmptyKey)
            {
                Set(oldKeys[i], oldValues[i]);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int HashIndex(ulong key, int mask)
    {
        // SplitMix64 finalizer bit-mix for sequential NTFS FRNs.
        key ^= key >> 30;
        key *= 0xbf58476d1ce4e5b9UL;
        key ^= key >> 27;
        key *= 0x94d049bb133111ebUL;
        key ^= key >> 31;
        return (int)(key & (uint)mask);
    }
}
