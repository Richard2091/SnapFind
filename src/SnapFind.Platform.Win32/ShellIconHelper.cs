using System.IO;
using System.Runtime.InteropServices;

namespace SnapFind.Platform.Win32;

/// <summary>
/// Bounded-concurrency (2 workers) Shell icon extractor with 200 ms hard timeout and UNC safety.
/// Caller must convert HICON immediately and invoke DestroyIconHandle to avoid GDI handle leaks.
/// </summary>
public sealed class ShellIconHelper : IDisposable
{
    private static readonly TimeSpan HardTimeout = TimeSpan.FromMilliseconds(200);
    private readonly SemaphoreSlim _concurrency = new(2, 2);

    public async Task<nint> ExtractIconHandleAsync(string fullPath, bool isDir, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return 0;
        }

        if (!await _concurrency.WaitAsync(HardTimeout, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        try
        {
            Task<nint> task = Task.Run(() =>
            {
                var info = new Win32Native.ShFileInfoW();
                uint flags = Win32Native.ShgfiIcon | Win32Native.ShgfiLargeIcon;
                uint attrs = isDir ? Win32Native.FileAttributeDirectory : Win32Native.FileAttributeNormal;

                if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
                {
                    flags |= Win32Native.ShgfiUseFileAttributes;
                }

                nint res = Win32Native.SHGetFileInfoW(
                    fullPath,
                    attrs,
                    ref info,
                    (uint)Marshal.SizeOf<Win32Native.ShFileInfoW>(),
                    flags);

                return res != 0 ? info.hIcon : 0;
            }, CancellationToken.None);

            return await task.WaitAsync(HardTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            return 0;
        }
        finally
        {
            _concurrency.Release();
        }
    }

    public static void DestroyIconHandle(nint hIcon)
    {
        if (hIcon != 0)
        {
            _ = Win32Native.DestroyIcon(hIcon);
        }
    }

    public void Dispose()
    {
        _concurrency.Dispose();
    }
}
