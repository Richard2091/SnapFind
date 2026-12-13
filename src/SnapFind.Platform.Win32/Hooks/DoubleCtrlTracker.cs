namespace SnapFind.Platform.Win32.Hooks;

/// <summary>
/// Clean state machine detecting Listary-style double-tap of the Ctrl key without triggering
/// on Ctrl+C/V/G shortcuts or held key auto-repeat.
/// </summary>
public sealed class DoubleCtrlTracker
{
    public const uint DefaultMaxIntervalMs = 380;

    private bool _isCtrlDown;
    private bool _ctrlDirtied;
    private bool _armedFirstRelease;
    private uint _firstReleaseTickMs;

    public static bool IsCtrlVirtualKey(uint vkCode)
        => vkCode is 0x11 or 0xA2 or 0xA3; // VK_CONTROL, VK_LCONTROL, VK_RCONTROL

    public bool OnKeyEvent(uint vkCode, bool isKeyDown, uint timestampMs, uint maxIntervalMs = DefaultMaxIntervalMs)
    {
        if (!IsCtrlVirtualKey(vkCode))
        {
            // Any other key cancels the clean double-Ctrl sequence immediately.
            if (isKeyDown)
            {
                if (_isCtrlDown)
                {
                    _ctrlDirtied = true;
                }

                _armedFirstRelease = false;
            }

            return false;
        }

        if (isKeyDown)
        {
            if (_isCtrlDown)
            {
                // Auto-repeat while Ctrl is held down must not count as a fresh press.
                return false;
            }

            _isCtrlDown = true;
            _ctrlDirtied = false;
            return false;
        }

        // Ctrl key released
        if (!_isCtrlDown)
        {
            return false;
        }

        _isCtrlDown = false;
        if (_ctrlDirtied)
        {
            _ctrlDirtied = false;
            _armedFirstRelease = false;
            return false;
        }

        if (_armedFirstRelease && unchecked(timestampMs - _firstReleaseTickMs) <= maxIntervalMs)
        {
            _armedFirstRelease = false;
            return true;
        }

        _armedFirstRelease = true;
        _firstReleaseTickMs = timestampMs;
        return false;
    }

    public void Reset()
    {
        _isCtrlDown = false;
        _ctrlDirtied = false;
        _armedFirstRelease = false;
        _firstReleaseTickMs = 0;
    }
}
