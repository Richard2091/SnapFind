using System.ComponentModel;
using System.Diagnostics;

namespace SnapFind.Core.Service;

public enum ServiceLaunchStatus
{
    Launched = 0,
    UacDeclined = 1,
    ExecutableNotFound = 2,
    Failed = 3
}

public sealed record ServiceLaunchResult(ServiceLaunchStatus Status, int? ProcessId = null, string? ErrorMessage = null);

/// <summary>
/// Launches SnapFind.Service in --standalone mode with --parent-pid and gracefully reports UAC cancellation.
/// </summary>
public static class StandaloneServiceLauncher
{
    private const int Win32ErrorCancelled = 1223;

    public static string? FindServiceExecutable(string? baseDirectory = null)
    {
        string dir = baseDirectory ?? AppContext.BaseDirectory;
        string direct = Path.Combine(dir, "SnapFind.Service.exe");
        if (File.Exists(direct))
        {
            return direct;
        }

        // Dev build fallback: walk up from SnapFind.App/bin/... to sibling SnapFind.Service/bin/...
        DirectoryInfo? current = new(dir);
        for (int i = 0; i < 6 && current is not null; i++)
        {
            string candidate = Path.Combine(current.FullName, "SnapFind.Service", "bin", "Debug", "net10.0-windows", "SnapFind.Service.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            candidate = Path.Combine(current.FullName, "SnapFind.Service", "bin", "Release", "net10.0-windows", "SnapFind.Service.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return null;
    }

    public static ServiceLaunchResult LaunchStandalone(
        string pipeName = "SnapFind.Ipc.v1",
        bool requestElevation = true,
        bool useMock = false,
        string? executablePathOverride = null)
    {
        string? exePath = executablePathOverride ?? FindServiceExecutable();
        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
        {
            return new ServiceLaunchResult(ServiceLaunchStatus.ExecutableNotFound, ErrorMessage: "SnapFind.Service.exe not found.");
        }

        string args = $"--standalone --parent-pid {Environment.ProcessId} --pipe \"{pipeName}\"" +
                      (useMock ? " --mock" : string.Empty);

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = args,
            UseShellExecute = requestElevation,
            CreateNoWindow = !requestElevation,
            WindowStyle = ProcessWindowStyle.Hidden
        };

        if (requestElevation)
        {
            startInfo.Verb = "runas";
        }

        try
        {
            Process? proc = Process.Start(startInfo);
            return proc is not null
                ? new ServiceLaunchResult(ServiceLaunchStatus.Launched, proc.Id)
                : new ServiceLaunchResult(ServiceLaunchStatus.Failed, ErrorMessage: "Process.Start returned null.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Win32ErrorCancelled)
        {
            return new ServiceLaunchResult(ServiceLaunchStatus.UacDeclined, ErrorMessage: "User declined UAC elevation.");
        }
        catch (Exception ex)
        {
            return new ServiceLaunchResult(ServiceLaunchStatus.Failed, ErrorMessage: ex.Message);
        }
    }
}
