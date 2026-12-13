namespace SnapFind.Engine.Storage;

public static class NtfsConstants
{
    public const uint FileAttributeHidden = 0x00000002;
    public const uint FileAttributeSystem = 0x00000004;
    public const uint FileAttributeDirectory = 0x00000010;

    public const uint UsnReasonFileCreate = 0x00000100;
    public const uint UsnReasonFileDelete = 0x00000200;
    public const uint UsnReasonRenameOldName = 0x00001000;
    public const uint UsnReasonRenameNewName = 0x00002000;
    public const uint UsnReasonClose = 0x80000000;
}

public readonly record struct RawUsnRecord(
    ulong Frn,
    ulong ParentFrn,
    string Name,
    uint FileAttributes,
    uint UsnReason);
