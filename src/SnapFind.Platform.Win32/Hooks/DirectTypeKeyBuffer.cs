using System.Text;

namespace SnapFind.Platform.Win32.Hooks;

/// <summary>
/// Thread-safe FIFO keystroke buffer capturing rapid keystrokes during the ~15-30 ms
/// Explorer mini-popup activation window so no initial character is ever dropped or reordered.
/// </summary>
public sealed class DirectTypeKeyBuffer
{
    private readonly Lock _lock = new();
    private readonly List<char> _chars = new(16);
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
            _chars.Clear();
            _chars.Add(initialChar);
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

            if (_chars.Count < 32)
            {
                _chars.Add(ch);
            }

            return true;
        }
    }

    public bool TryBackspaceDuringTransition()
    {
        lock (_lock)
        {
            if (!_isTransitioning)
            {
                return false;
            }

            if (_chars.Count > 0)
            {
                _chars.RemoveAt(_chars.Count - 1);
            }

            return true;
        }
    }

    public string CompleteTransitionAndDrain()
    {
        lock (_lock)
        {
            _isTransitioning = false;
            if (_chars.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(_chars.Count);
            foreach (char ch in _chars)
            {
                sb.Append(ch);
            }

            _chars.Clear();
            return sb.ToString();
        }
    }

    public void CancelTransition()
    {
        lock (_lock)
        {
            _isTransitioning = false;
            _chars.Clear();
        }
    }
}
