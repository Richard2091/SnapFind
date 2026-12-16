using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace SnapFind.Platform.Win32;

public static class CommonToolLauncher
{
    public static bool UsesCurrentFolder(string itemKey) =>
        itemKey is "sys:tool:cmd" or "sys:tool:cmda" or "sys:tool:psh" or "sys:tool:psha";

    // Only a fixed target and fixed arguments can be launched. The user's text is never a command line.
    public static ProcessStartInfo? CreateStartInfo(string itemKey, string? explorerFolder = null)
    {
        string system = Environment.SystemDirectory;
        string? program = itemKey switch
        {
            "sys:tool:cmd" or "sys:tool:cmda" => "cmd.exe",
            "sys:tool:psh" or "sys:tool:psha" => @"WindowsPowerShell\v1.0\powershell.exe",
            "sys:tool:hosts" or "sys:tool:notepad" => "notepad.exe",
            "sys:tool:taskmgr" => "taskmgr.exe",
            "sys:tool:calc" => "calc.exe",
            "sys:tool:uninstall" or "sys:tool:connections" => "control.exe",
            _ => null
        };
        if (program is null) return null;

        var info = new ProcessStartInfo(Path.Combine(system, program)) { UseShellExecute = true, WorkingDirectory = system };
        if (UsesCurrentFolder(itemKey))
        {
            info.WorkingDirectory = explorerFolder is not null && Path.IsPathFullyQualified(explorerFolder)
                && !explorerFolder.StartsWith(@"\\", StringComparison.Ordinal)
                ? explorerFolder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }
        if (itemKey is "sys:tool:cmda" or "sys:tool:psha") info.Verb = "runas";
        string? argument = itemKey switch
        {
            "sys:tool:hosts" => @"drivers\etc\hosts",
            "sys:tool:uninstall" => "appwiz.cpl",
            "sys:tool:connections" => "ncpa.cpl",
            _ => null
        };
        if (argument is not null) info.ArgumentList.Add(Path.Combine(system, argument));
        return info;
    }

    public static bool Launch(string itemKey, string? explorerFolder)
    {
        ProcessStartInfo? info = CreateStartInfo(itemKey, explorerFolder);
        if (info is null) return false;
        try
        {
            using Process? started = Process.Start(info);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return false; // The user cancelled the system confirmation.
        }
    }
}
