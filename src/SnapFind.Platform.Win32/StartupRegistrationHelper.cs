using Microsoft.Win32;

namespace SnapFind.Platform.Win32;

/// <summary>
/// Manages per-user logon auto-start via HKCU\Software\Microsoft\Windows\CurrentVersion\Run.
/// </summary>
public static class StartupRegistrationHelper
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SnapFind";

    public static bool IsEnabled() => TryGetEnabled(out bool enabled) && enabled;

    public static bool TryGetEnabled(out bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: false);
            enabled = false;
            if (key is null) return false;
            if (!key.GetValueNames().Contains(ValueName, StringComparer.OrdinalIgnoreCase)) return true;
            if (key.GetValue(ValueName) is not string command) return false;
            enabled = !string.IsNullOrWhiteSpace(command);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
        {
            enabled = false;
            return false;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunSubKey, writable: true);
            if (key is null) return;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                {
                    key.SetValue(ValueName, $"\"{exePath}\" --minimized");
                }
            }
            else
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry policy restrictions cleanly.
        }
    }
}
