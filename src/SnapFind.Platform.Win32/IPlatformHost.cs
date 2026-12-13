namespace SnapFind.Platform.Win32;

/// <summary>
/// Boundary interface isolating all user32/shell32/COM/UIA calls from SnapFind.App.
/// Implemented progressively starting in M2.
/// </summary>
public interface IPlatformHost : IAsyncDisposable
{
    int GetSystemDpiForWindow(nint hwnd);
}
