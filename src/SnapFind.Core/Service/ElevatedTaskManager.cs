using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace SnapFind.Core.Service;

/// <summary>
/// Manages the one-time elevated Task Scheduler job ("SnapFind.IndexService")
/// so daily SnapFind launches connect directly to the persistent NTFS indexer
/// without repeated UAC prompts.
/// </summary>
public static class ElevatedTaskManager
{
    public const string TaskName = "SnapFind.IndexService";
    public const string SharedPipeName = "SnapFind.Ipc.v1";

    private const int Win32ErrorCancelled = 1223;

    public static string BuildCreateTaskArguments(string serviceExePath, string pipeName = SharedPipeName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        string taskRunCommand = $"\\\"{serviceExePath}\\\" --standalone --pipe {pipeName}";
        return $"/Create /TN \"{TaskName}\" /TR \"{taskRunCommand}\" /SC ONLOGON /RL HIGHEST /F";
    }

    public static bool IsTaskInstalled()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{TaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null) return false;
            if (!proc.WaitForExit(3000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return false;
            }

            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> IsSharedPipeReachableAsync(
        string pipeName = SharedPipeName,
        int timeoutMs = 250,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            await client.ConnectAsync(timeoutMs, cancellationToken).ConfigureAwait(false);
            return client.IsConnected;
        }
        catch
        {
            return false;
        }
    }

    public static bool TryStartScheduledTask()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Run /TN \"{TaskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (proc is null) return false;
            if (!proc.WaitForExit(3000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return false;
            }

            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) InstallAndStartElevatedTask(string? serviceExePathOverride = null)
    {
        string? exePath = serviceExePathOverride ?? StandaloneServiceLauncher.FindServiceExecutable();
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return (false, "未找到 SnapFind.Service.exe，无法注册后台索引任务。");
        }

        string createArgs = BuildCreateTaskArguments(exePath);
        string cmdArgs = $"/c schtasks.exe {createArgs} && schtasks.exe /Run /TN \"{TaskName}\"";

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = cmdArgs,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });

            if (proc is null)
            {
                return (false, "无法启动计划任务注册进程。");
            }

            if (!proc.WaitForExit(15000))
            {
                return (false, "注册计划任务超时，请重试。");
            }

            return proc.ExitCode == 0
                ? (true, "已授权并启动后台 NTFS 极速索引任务，后续开机将免 UAC 自动连接。")
                : (false, $"计划任务注册返回错误代码 {proc.ExitCode}。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
        {
            return (false, "已取消管理员授权，将继续按当前模式运行。");
        }
        catch (Exception ex)
        {
            return (false, $"注册计划任务失败: {ex.Message}");
        }
    }

    public static (bool Success, string Message) UninstallElevatedTask()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Delete /TN \"{TaskName}\" /F",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            });

            if (proc is null)
            {
                return (false, "无法启动计划任务移除进程。");
            }

            if (!proc.WaitForExit(10000))
            {
                return (false, "移除计划任务超时。");
            }

            return proc.ExitCode == 0
                ? (true, "已移除开机免 UAC 索引计划任务。")
                : (false, $"移除计划任务返回错误代码 {proc.ExitCode}。");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
        {
            return (false, "已取消管理员授权。");
        }
        catch (Exception ex)
        {
            return (false, $"移除计划任务失败: {ex.Message}");
        }
    }
}
