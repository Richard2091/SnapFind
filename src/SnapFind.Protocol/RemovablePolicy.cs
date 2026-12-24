using Microsoft.Win32;

namespace SnapFind.Protocol;

public static class RemovablePolicy
{
    private const string Key = @"SOFTWARE\SnapFind";
    private const string Name = "IndexRemovableDrives";

    public static bool Enabled
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            try
            {
                using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var settings = root.OpenSubKey(Key);
                return settings?.GetValue(Name) is 1;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                return false;
            }
        }
        set
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var settings = root.CreateSubKey(Key);
            settings.SetValue(Name, value ? 1 : 0, RegistryValueKind.DWord);
        }
    }
}
