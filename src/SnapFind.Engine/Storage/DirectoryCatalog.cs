namespace SnapFind.Engine.Storage;

// Synthetic IDs survive renames within a scan generation. Each notification
// reconciles the containing directory, so coalesced and repeated events are safe.
internal sealed class DirectoryCatalog(string root)
{
    internal const ulong RootId = 1;
    internal const ulong SnapshotMarker = 0x5346444952454354;
    private ulong _next = RootId;
    private readonly Entry _root = new(RootId, "", FileAttributes.Directory);
    private sealed class Entry(ulong id, string name, FileAttributes attributes)
    {
        public readonly ulong Id = id;
        public readonly string Name = name;
        public FileAttributes Attributes = attributes;
        public Dictionary<string, Entry>? Children = (attributes & FileAttributes.Directory) == 0
            ? null : new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly record struct Item(string Name, FileAttributes Attributes);
    private readonly record struct Folder(string Path, Entry Node);

    private static List<Item> Read(Folder folder, CancellationToken token)
    {
        List<Item> result = [];
        try
        {
            var directory = new DirectoryInfo(folder.Path);
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return result;
            foreach (var child in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                var attr = child.Attributes;
                if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                if (folder.Node.Id == RootId && (child.Name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) ||
                    child.Name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase) ||
                    child.Name.Equals("$Extend", StringComparison.OrdinalIgnoreCase))) continue;
                result.Add(new(child.Name, attr));
            }
        }
        catch (Exception ex) when (folder.Node.Id != RootId && ex is UnauthorizedAccessException or DirectoryNotFoundException)
        {
            result.Clear();
        }
        return result;
    }

    public List<RawUsnRecord> Scan(CancellationToken token, Action<int>? report = null) =>
        Reconcile([root], token, report);

    public List<RawUsnRecord> Reconcile(IEnumerable<string> parents, CancellationToken token, Action<int>? report = null)
    {
        List<RawUsnRecord> changes = [];
        Queue<Folder> pending = new();
        HashSet<ulong> queued = [];
        foreach (string path in parents.OrderBy(p => p.Length))
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            Entry current = _root;
            string resolved = root;
            foreach (string segment in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!current.Children!.TryGetValue(segment, out var child) || child.Children == null) break;
                current = child;
                resolved = Path.Combine(resolved, child.Name);
            }
            if (queued.Add(current.Id)) pending.Enqueue(new(resolved, current));
        }

        int nextReport = 10000;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = token };
        while (pending.Count != 0)
        {
            token.ThrowIfCancellationRequested();
            var batch = new Folder[Math.Min(32, pending.Count)];
            for (int i = 0; i < batch.Length; i++) batch[i] = pending.Dequeue();
            var listings = new List<Item>[batch.Length];
            Parallel.For(0, batch.Length, options, i => listings[i] = Read(batch[i], token));
            for (int i = 0; i < batch.Length; i++)
            {
                var folder = batch[i];
                var old = folder.Node.Children;
                if (old == null) continue; // detached by a parent in this batch
                var updated = new Dictionary<string, Entry>(listings[i].Count, StringComparer.OrdinalIgnoreCase);
                foreach (var item in listings[i])
                {
                    token.ThrowIfCancellationRequested();
                    if (old.Remove(item.Name, out var entry) &&
                        (entry.Name != item.Name || ((entry.Attributes ^ item.Attributes) & FileAttributes.Directory) != 0))
                    {
                        Remove(entry);
                        entry = null;
                    }
                    if (entry == null)
                    {
                        entry = new(++_next, item.Name, item.Attributes);
                        if (entry.Children != null) pending.Enqueue(new(Path.Combine(folder.Path, item.Name), entry));
                    }
                    else if (entry.Attributes == item.Attributes)
                    {
                        updated.Add(entry.Name, entry);
                        continue;
                    }
                    entry.Attributes = item.Attributes;
                    updated.Add(entry.Name, entry);
                    changes.Add(new(entry.Id, folder.Node.Id, item.Name, (uint)item.Attributes, 0));
                }
                foreach (var removed in old.Values) Remove(removed);
                folder.Node.Children = updated;
            }
            if (changes.Count >= nextReport)
            {
                report?.Invoke(changes.Count);
                nextReport = changes.Count + 10000;
            }
        }
        return changes;

        void Remove(Entry entry)
        {
            Stack<Entry> stack = new();
            stack.Push(entry);
            while (stack.TryPop(out var node))
            {
                token.ThrowIfCancellationRequested();
                if (node.Children != null)
                {
                    foreach (var child in node.Children.Values) stack.Push(child);
                    node.Children = null;
                }
                changes.Add(new(node.Id, 0, node.Name, 0, NtfsConstants.UsnReasonFileDelete));
            }
        }
    }
}
