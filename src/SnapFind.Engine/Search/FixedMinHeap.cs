namespace SnapFind.Engine.Search;

public readonly record struct ScoredSlot(int Score, int Slot);

/// <summary>
/// Fixed-capacity min-heap for O(log K) thread-local Top-N collection without sorting all 2M entries.
/// </summary>
public sealed class FixedMinHeap
{
    private readonly ScoredSlot[] _items;
    private int _count;

    public FixedMinHeap(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _items = new ScoredSlot[capacity];
    }

    public int Count => _count;
    public int Capacity => _items.Length;

    public void Push(int score, int slot)
    {
        if (_count < _items.Length)
        {
            _items[_count] = new ScoredSlot(score, slot);
            SiftUp(_count);
            _count++;
            return;
        }

        if (score <= _items[0].Score)
        {
            return;
        }

        _items[0] = new ScoredSlot(score, slot);
        SiftDown(0);
    }

    public ReadOnlySpan<ScoredSlot> AsSpan() => _items.AsSpan(0, _count);

    private void SiftUp(int idx)
    {
        while (idx > 0)
        {
            int parent = (idx - 1) >> 1;
            if (_items[idx].Score >= _items[parent].Score)
            {
                break;
            }

            (_items[idx], _items[parent]) = (_items[parent], _items[idx]);
            idx = parent;
        }
    }

    private void SiftDown(int idx)
    {
        while (true)
        {
            int left = (idx << 1) + 1;
            if (left >= _count) break;

            int right = left + 1;
            int smallest = (right < _count && _items[right].Score < _items[left].Score) ? right : left;
            if (_items[idx].Score <= _items[smallest].Score)
            {
                break;
            }

            (_items[idx], _items[smallest]) = (_items[smallest], _items[idx]);
            idx = smallest;
        }
    }
}
