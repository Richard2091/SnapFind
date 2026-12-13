using System.Diagnostics;

namespace SnapFind.Service;

/// <summary>
/// Watches the UI parent process in --standalone mode and triggers shutdown within &lt; 3 seconds if it exits.
/// </summary>
public static class ParentProcessWatchdog
{
    public static Task MonitorAsync(
        int parentPid,
        CancellationTokenSource shutdownCts,
        TimeSpan? pollInterval = null)
    {
        TimeSpan interval = pollInterval ?? TimeSpan.FromMilliseconds(400);

        return Task.Run(async () =>
        {
            Process? parentProcess = null;
            try
            {
                parentProcess = Process.GetProcessById(parentPid);
            }
            catch (ArgumentException)
            {
                await shutdownCts.CancelAsync().ConfigureAwait(false);
                return;
            }

            try
            {
                while (!shutdownCts.IsCancellationRequested)
                {
                    if (parentProcess.HasExited)
                    {
                        await shutdownCts.CancelAsync().ConfigureAwait(false);
                        return;
                    }

                    await Task.Delay(interval, shutdownCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Shutdown already requested.
            }
            catch (Exception)
            {
                await shutdownCts.CancelAsync().ConfigureAwait(false);
            }
            finally
            {
                parentProcess.Dispose();
            }
        });
    }
}
