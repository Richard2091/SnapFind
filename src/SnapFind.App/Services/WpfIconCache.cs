using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFind.Core.Frecency;
using SnapFind.Platform.Win32;
using SnapFind.Plugins.Apps;

namespace SnapFind.App.Services;

/// <summary>
/// Thread-safe LRU cache converting Win32 Shell HICONs into frozen WPF ImageSources with zero GDI leaks.
/// </summary>
public sealed class WpfIconCache : IDisposable
{
    private const int Capacity = 512;
    private readonly ShellIconHelper _helper = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, ImageSource Image)>> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, ImageSource Image)> _lru = new();

    public Task<ImageSource?> GetIconAsync(string fullPath, bool isDir, CancellationToken cancellationToken = default)
        => GetIconAsync(fullPath, isDir, false, cancellationToken);

    public async Task<ImageSource?> GetIconAsync(string fullPath, bool isDir, bool isApplication,
        CancellationToken cancellationToken = default)
    {
        bool packaged = isApplication && !isDir && AppsPlugin.IsPackagedApp(fullPath);
        if (!packaged && !FrecencyStore.IsLocalFileSystemPath(fullPath))
        {
            return null;
        }

        bool applicationShortcut = packaged || isApplication && !isDir &&
            (fullPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
             || fullPath.EndsWith(".appref-ms", StringComparison.OrdinalIgnoreCase));
        string cacheKey = applicationShortcut ? "app:" + fullPath : BuildCacheKey(fullPath, isDir);
        if (TryGetCached(cacheKey, out ImageSource? cached))
        {
            return cached;
        }

        nint hIcon = await _helper.ExtractIconHandleAsync(fullPath, isDir, applicationShortcut, cancellationToken).ConfigureAwait(false);
        if (hIcon == 0)
        {
            return null;
        }

        try
        {
            BitmapSource bmp = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmp.Freeze();
            PutCache(cacheKey, bmp);
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            ShellIconHelper.DestroyIconHandle(hIcon);
        }
    }

    private static string BuildCacheKey(string fullPath, bool isDir)
    {
        if (isDir)
        {
            return "__dir__";
        }

        string ext = Path.GetExtension(fullPath);
        if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".ico", StringComparison.OrdinalIgnoreCase))
        {
            return fullPath;
        }

        return string.IsNullOrEmpty(ext) ? "__file__" : ext;
    }

    private bool TryGetCached(string key, out ImageSource? image)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                image = node.Value.Image;
                return true;
            }
        }

        image = null;
        return false;
    }

    private void PutCache(string key, ImageSource image)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                existing.Value = (key, image);
                _lru.AddFirst(existing);
                return;
            }

            if (_map.Count >= Capacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<(string, ImageSource)>((key, image));
            _lru.AddFirst(node);
            _map[key] = node;
        }
    }

    public void Dispose()
    {
        _helper.Dispose();
    }
}
