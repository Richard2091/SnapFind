using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace SnapFind.Platform.Win32;

/// <summary>
/// Windows shell utility actions for Listary-style item context operations.
/// </summary>
public static unsafe class ShellActionHelper
{
    private const int Win32ErrorCancelled = 1223;

    public static bool ShowFileProperties(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            fixed (char* verbPtr = "properties")
            fixed (char* filePtr = path)
            {
                var info = new Win32Native.ShellExecuteInfoW
                {
                    cbSize = sizeof(Win32Native.ShellExecuteInfoW),
                    fMask = Win32Native.SeeMaskInvokeIdList,
                    lpVerb = verbPtr,
                    lpFile = filePtr,
                    nShow = Win32Native.SwShow
                };

                return Win32Native.ShellExecuteExW(ref info);
            }
        }
        catch
        {
            return false;
        }
    }

    public static bool OpenTerminalInDirectory(string path)
    {
        string? targetDir = Directory.Exists(path)
            ? path
            : Path.GetDirectoryName(path);

        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
        {
            return false;
        }

        try
        {
            string? wtPath = FindWindowsTerminal();
            if (!string.IsNullOrEmpty(wtPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = wtPath,
                    Arguments = $"-d \"{targetDir}\"",
                    UseShellExecute = true
                });
                return true;
            }
        }
        catch
        {
            // Fall back to PowerShell if Windows Terminal launch fails.
        }

        try
        {
            string escapedDir = targetDir.Replace("'", "''", StringComparison.Ordinal);
            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoExit -Command \"Set-Location -LiteralPath '{escapedDir}'\"",
                WorkingDirectory = targetDir,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool RunElevated(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindWindowsTerminal()
    {
        string localWt = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "WindowsApps",
            "wt.exe");

        return File.Exists(localWt) ? localWt : null;
    }
}
