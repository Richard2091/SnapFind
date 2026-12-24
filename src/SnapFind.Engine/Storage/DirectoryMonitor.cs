using System.Threading.Channels;

namespace SnapFind.Engine.Storage;

internal sealed class DirectoryMonitor : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private readonly Channel<string> _changes = Channel.CreateBounded<string>(8192);
    private volatile bool _lost;

    public DirectoryMonitor(string root)
    {
        try
        {
            _watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 65536,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes
            };
            _watcher.Created += Changed;
            _watcher.Deleted += Changed;
            _watcher.Changed += Changed;
            _watcher.Renamed += (_, e) => { Add(e.OldFullPath); Add(e.FullPath); };
            _watcher.Error += (_, _) => _lost = true;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    private void Changed(object sender, FileSystemEventArgs e) => Add(e.FullPath);
    private void Add(string path)
    {
        if (Path.GetDirectoryName(path) is not { } parent || !_changes.Writer.TryWrite(parent)) _lost = true;
    }

    public bool CanWatch => _watcher != null;
    public bool TryDrain(out HashSet<string> parents)
    {
        parents = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < 8192 && _changes.Reader.TryRead(out var parent); i++) parents.Add(parent);
        return !_lost;
    }

    public void Dispose() => _watcher?.Dispose();
}
