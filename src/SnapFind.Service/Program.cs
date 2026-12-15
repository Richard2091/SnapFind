using System.ComponentModel;

namespace SnapFind.Service;

public static class Program
{
    public static int Main(string[] args)
    {
        ServiceOptions options = ServiceOptions.Parse(args);

        if (options.RunAsWindowsService)
        {
            try
            {
                if (WindowsServiceHost.TryRunAsService(
                        ServiceOptions.WindowsServiceName,
                        (onListening, stopToken) => ServerRunner.Run(options, onListening, stopToken),
                        out int serviceExitCode))
                {
                    return serviceExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                return ex.NativeErrorCode != 0 ? ex.NativeErrorCode : 1;
            }

            // Not launched by the SCM (e.g. "SnapFind.Service.exe --service" from a console): run in the foreground
            // with service-mode pipe security, like Microsoft.Extensions.Hosting's UseWindowsService fallback.
        }

        using var shutdownCts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdownCts.Cancel();
        };

        return ServerRunner.Run(options, static () => { }, shutdownCts.Token);
    }
}
