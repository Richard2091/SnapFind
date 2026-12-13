using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SnapFind.Platform.Win32;

/// <summary>
/// Reads Windows Personalize theme preference and detects live system Light/Dark broadcasts.
/// </summary>
public static class SystemThemeDetector
{
    private const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    public static bool ParseAppsUseLightTheme(object? registryValue, bool fallbackIsDark = false)
    {
        return registryValue switch
        {
            int intVal => intVal == 0,
            uint uintVal => uintVal == 0,
            _ => fallbackIsDark
        };
    }

    public static bool IsSystemDarkMode()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey, writable: false);
            object? val = key?.GetValue(AppsUseLightThemeValue);
            return ParseAppsUseLightTheme(val, fallbackIsDark: false);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSystemThemeChangeMessage(int msg, nint lParam)
    {
        if (msg != Win32Native.WmSettingChange)
        {
            return false;
        }

        if (lParam == 0)
        {
            return true;
        }

        string? area = Marshal.PtrToStringUni(lParam);
        return string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase);
    }
}
