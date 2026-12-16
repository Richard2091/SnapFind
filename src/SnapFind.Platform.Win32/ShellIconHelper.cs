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

    public Task<nint> ExtractIconHandleAsync(string fullPath, bool isDir, CancellationToken cancellationToken = default)
        => ExtractIconHandleAsync(fullPath, isDir, false, cancellationToken);

    public async Task<nint> ExtractIconHandleAsync(string fullPath, bool isDir, bool applicationShortcut,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return 0;
        }

        if (!await _concurrency.WaitAsync(HardTimeout, cancellationToken).ConfigureAwait(false))
        {
            return 0;
        }

        Task<nint> task = Task.Run(() =>
        {
            try
            {
                var info = new Win32Native.ShFileInfoW();
                if (applicationShortcut && fullPath.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
                {
                    if (Win32Native.SHParseDisplayName(fullPath, 0, out nint pidl, 0, 0) < 0 || pidl == 0) return 0;
                    try
                    {
                        const uint shgfiPidl = 0x8;
                        return Win32Native.GetShellItemInfo(pidl, 0, ref info, (uint)Marshal.SizeOf<Win32Native.ShFileInfoW>(),
                            shgfiPidl | Win32Native.ShgfiIcon | Win32Native.ShgfiLargeIcon) != 0 ? info.hIcon : 0;
                    }
                    finally { Marshal.FreeCoTaskMem(pidl); }
                }
                // 应用只取系统图像列表中的原图，保留自定义图标，无需解析或执行快捷方式。
                uint flags = applicationShortcut ? Win32Native.ShgfiSysIconIndex : Win32Native.ShgfiIcon;
                flags |= Win32Native.ShgfiLargeIcon;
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

                if (res == 0) return (nint)0;
                const uint transparent = 1;
                return applicationShortcut ? Win32Native.ImageList_GetIcon(res, info.iIcon, transparent) : info.hIcon;
            }
            finally
            {
                try { _concurrency.Release(); }
                catch (ObjectDisposedException) { /* 应用退出时仍有系统图标查询在运行。 */ }
            }
        }, CancellationToken.None);

        try
        {
            return await task.WaitAsync(HardTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // 超时或取消只结束等待，稍后系统返回的句柄仍须释放。
            _ = task.ContinueWith(static t =>
            {
                if (t.IsCompletedSuccessfully) DestroyIconHandle(t.Result);
                else _ = t.Exception;
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return 0;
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
