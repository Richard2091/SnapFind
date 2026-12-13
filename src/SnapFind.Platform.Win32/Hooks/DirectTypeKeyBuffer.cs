using System.Text;

namespace SnapFind.Platform.Win32.Hooks;

/// <summary>
/// Thread-safe FIFO keystroke buffer capturing rapid keystrokes during the ~15-30 ms
/// Explorer mini-popup activation window so no initial character is ever dropped or reordered.
/// </summary>
public sealed class DirectTypeKeyBuffer
{
    private readonly Lock _lock = new();
    private readonly Queue<char> _queue = new(16);
    private bool _isTransitioning;

    public bool IsTransitioning
    {
        get
        {
            lock (_lock)
            {
                return _isTransitioning;
            }
        }
    }

    public void StartTransition(char initialChar)
    {
        lock (_lock)
        {
            _queue.Clear();
            _queue.Enqueue(initialChar);
            _isTransitioning = true;
        }
    }

    public bool TryEnqueueDuringTransition(char ch)
    {
        lock (_lock)
        {
            if (!_isTransitioning)
            {
                return false;
            }

            if (_queue.Count < 32)
            {
                _queue.Enqueue(ch);
            }

            return true;
        }
    }

    public string CompleteTransitionAndDrain()
    {
        lock (_lock)
        {
            _isTransitioning = false;
            if (_queue.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(_queue.Count);
            while (_queue.Count > 0)
            {
                sb.Append(_queue.Dequeue());
            }

            return sb.ToString();
        }
    }

    public void CancelTransition()
    {
        lock (_lock)
        {
            _isTransitioning = false;
            _queue.Clear();
        }
    }
}
