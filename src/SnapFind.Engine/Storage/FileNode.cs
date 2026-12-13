using System.Runtime.InteropServices;

namespace SnapFind.Engine.Storage;

/// <summary>
/// Pure unmanaged value type (24 bytes, zero managed references) for zero Gen2 GC pointer scanning.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct FileNode
{
    public ulong Frn;
    public int ParentSlot;
    public int NameOffset;
    public int PinyinSlot;
    public ushort NameLength;
    public EntryFlags Flags;
    private byte _reserved;
}
