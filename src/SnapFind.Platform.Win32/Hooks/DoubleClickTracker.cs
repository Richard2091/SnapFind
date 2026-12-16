namespace SnapFind.Platform.Win32.Hooks;

/// <summary>
/// Pure double-click detector strictly honoring OS GetDoubleClickTime &amp; SM_CXDOUBLECLK/SM_CYDOUBLECLK tolerances.
/// </summary>
public sealed class DoubleClickTracker
{
    private long _lastClickMs;
    private int _lastX;
    private int _lastY;
    private bool _hasLast;

    public static TimeSpan DoubleClickInterval => TimeSpan.FromMilliseconds(Win32Native.GetDoubleClickTime());

    public bool RegisterClick(int x, int y, long timestampMs, uint maxIntervalMs, int maxDx, int maxDy)
    {
        if (!_hasLast)
        {
            _hasLast = true;
            _lastClickMs = timestampMs;
            _lastX = x;
            _lastY = y;
            return false;
        }

        long deltaMs = timestampMs - _lastClickMs;
        int dx = Math.Abs(x - _lastX);
        int dy = Math.Abs(y - _lastY);

        if (deltaMs >= 0 && deltaMs <= maxIntervalMs && dx <= maxDx && dy <= maxDy)
        {
            _hasLast = false;
            return true;
        }

        _lastClickMs = timestampMs;
        _lastX = x;
        _lastY = y;
        return false;
    }
}
