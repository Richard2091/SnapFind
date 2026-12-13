using SnapFind.Core.Frecency;

namespace SnapFind.Core.Metadata;

public readonly record struct FileMetadataResult(long? SizeBytes, DateTime? ModifiedLocal);

/// <summary>
/// Bounded-concurrency (2 workers) + LRU cache lazy metadata loader (200 ms hard timeout) for visible Top-50 items only.
/// </summary>
public sealed class LazyMetadataEnricher : IDisposable
{
    private const int CacheCapacity = 512;
    private static readonly TimeSpan HardTimeout = TimeSpan.FromMilliseconds(200);

    private readonly SemaphoreSlim _concurrency = new(2, 2);
    private readonly Lock _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, FileMetadataResult Value)>> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, FileMetadataResult Value)> _lru = new();

    public bool TryGetCached(string fullPath, out FileMetadataResult metadata)
    {
        lock (_cacheLock)
        {
            if (_map.TryGetValue(fullPath, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                metadata = node.Value.Value;
                return true;
            }
        }

        metadata = default;
        return false;
    }

    public async Task<FileMetadataResult?> GetMetadataAsync(string fullPath, bool isDir, CancellationToken cancellationToken = default)
    {
        if (!FrecencyStore.IsLocalFileSystemPath(fullPath))
        {
            return null;
        }

        if (TryGetCached(fullPath, out FileMetadataResult cached))
        {
            return cached;
        }

        if (!await _concurrency.WaitAsync(HardTimeout, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        try
        {
            Task<FileMetadataResult?> ioTask = Task.Run(() =>
            {
                try
                {
                    if (isDir)
                    {
                        var dirInfo = new DirectoryInfo(fullPath);
                        if (!dirInfo.Exists) return (FileMetadataResult?)null;
                        return new FileMetadataResult(null, dirInfo.LastWriteTime);
                    }
                    else
                    {
                        var fileInfo = new FileInfo(fullPath);
                        if (!fileInfo.Exists) return (FileMetadataResult?)null;
                        return new FileMetadataResult(fileInfo.Length, fileInfo.LastWriteTime);
                    }
                }
                catch
                {
                    return (FileMetadataResult?)null;
                }
            }, CancellationToken.None);

            FileMetadataResult? result = await ioTask.WaitAsync(HardTimeout, cancellationToken).ConfigureAwait(false);
            if (result is { } valid)
            {
                PutCache(fullPath, valid);
            }

            return result;
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _concurrency.Release();
        }
    }

    private void PutCache(string key, FileMetadataResult value)
    {
        lock (_cacheLock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                existing.Value = (key, value);
                _lru.AddFirst(existing);
                return;
            }

            if (_map.Count >= CacheCapacity && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }

            var node = new LinkedListNode<(string, FileMetadataResult)>((key, value));
            _lru.AddFirst(node);
            _map[key] = node;
        }
    }

    public void Dispose()
    {
        _concurrency.Dispose();
    }
}
