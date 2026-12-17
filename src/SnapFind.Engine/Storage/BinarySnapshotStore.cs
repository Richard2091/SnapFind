using System.Runtime.InteropServices;

namespace SnapFind.Engine.Storage;

public interface ISnapshotStore
{
    VolumeIndex? TryLoad(string driveLetter, Guid expectedVolumeGuid, ulong expectedUsnJournalId, IEnumerable<string>? extraExcludedNames = null);
    void Save(VolumeIndex index);
}

/// <summary>
/// Atomic versioned binary snapshot store (Magic="SFSN", v2) for &lt; 200 ms cold starts + USN delta catch-up.
/// </summary>
public sealed class BinarySnapshotStore : ISnapshotStore
{
    private const uint Magic = 0x4E534653; // "SFSN"
    private const int FormatVersion = 2; // Pinyin runs now retain word boundaries.

    private readonly string _cacheDirectory;

    public BinarySnapshotStore(string? cacheDirectory = null)
    {
        _cacheDirectory = string.IsNullOrWhiteSpace(cacheDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SnapFind", "cache")
            : cacheDirectory;
    }

    public string GetSnapshotPath(string driveLetter)
    {
        string letter = driveLetter.Trim().TrimEnd(':', '\\', '/').ToUpperInvariant();
        return Path.Combine(_cacheDirectory, $"vol_{letter}.snap");
    }

    public VolumeIndex? TryLoad(
        string driveLetter,
        Guid expectedVolumeGuid,
        ulong expectedUsnJournalId,
        IEnumerable<string>? extraExcludedNames = null)
    {
        string path = GetSnapshotPath(driveLetter);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            using var reader = new BinaryReader(fs);

            if (reader.ReadUInt32() != Magic) return null;
            if (reader.ReadInt32() != FormatVersion) return null;

            string storedDrive = reader.ReadString();
            Guid storedGuid = new(reader.ReadBytes(16));
            ulong storedJournalId = reader.ReadUInt64();
            long lastUsn = reader.ReadInt64();
            ulong rootFrn = reader.ReadUInt64();
            int nodeCount = reader.ReadInt32();
            int tombstoneCount = reader.ReadInt32();

            if (expectedVolumeGuid != Guid.Empty && storedGuid != expectedVolumeGuid) return null;
            if (expectedUsnJournalId != 0 && storedJournalId != expectedUsnJournalId) return null;
            if (nodeCount <= 0 || nodeCount > 30_000_000) return null;

            var nodes = new List<FileNode>(nodeCount);
            CollectionsMarshal.SetCount(nodes, nodeCount);
            Span<byte> nodeBytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(nodes));
            int read = 0;
            while (read < nodeBytes.Length)
            {
                int n = reader.Read(nodeBytes.Slice(read));
                if (n == 0) return null;
                read += n;
            }

            Utf8NameArena arena = Utf8NameArena.ReadFrom(reader);
            Pinyin.PinyinPool pinyin = Pinyin.PinyinPool.ReadFrom(reader);

            return VolumeIndex.FromSnapshot(
                storedDrive,
                storedGuid,
                rootFrn,
                storedJournalId,
                lastUsn,
                nodes,
                arena,
                pinyin,
                tombstoneCount,
                extraExcludedNames);
        }
        catch
        {
            return null;
        }
    }

    public void Save(VolumeIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        Directory.CreateDirectory(_cacheDirectory);

        string targetPath = GetSnapshotPath(index.DriveLetter);
        string tempPath = $"{targetPath}.{Environment.ProcessId}.tmp";

        index.SyncLock.EnterReadLock();
        try
        {
            (List<FileNode> nodes, Utf8NameArena arena, Pinyin.PinyinPool pinyin, int tombstones) = index.ExportSnapshotStateUnsafe();

            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var writer = new BinaryWriter(fs))
            {
                writer.Write(Magic);
                writer.Write(FormatVersion);
                writer.Write(index.DriveLetter);
                writer.Write(index.VolumeGuid.ToByteArray());
                writer.Write(index.UsnJournalId);
                writer.Write(index.LastUsn);
                writer.Write(index.RootFrn);
                writer.Write(nodes.Count);
                writer.Write(tombstones);

                ReadOnlySpan<byte> nodeBytes = MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(nodes));
                writer.Write(nodeBytes);
                arena.WriteTo(writer);
                pinyin.WriteTo(writer);
                writer.Flush();
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            index.SyncLock.ExitReadLock();
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort */ }
            }
        }
    }
}
