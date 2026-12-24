using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SnapFind.Engine.Storage;

namespace SnapFind.Engine.Ntfs;

public sealed class UsnJournalResetException : Exception
{
    public int Win32ErrorCode { get; }

    public UsnJournalResetException(int errorCode, string message)
        : base(message)
    {
        Win32ErrorCode = errorCode;
    }
}

internal static unsafe class NtfsVolumeScanner
{
    private const int IoBufferSize = 64 * 1024;
    private const uint WatchReasonMask =
        NtfsConstants.UsnReasonFileCreate |
        NtfsConstants.UsnReasonFileDelete |
        NtfsConstants.UsnReasonRenameOldName |
        NtfsConstants.UsnReasonRenameNewName |
        NtfsConstants.UsnReasonClose;

    public static SafeFileHandle OpenVolumeHandle(string driveLetter)
    {
        string normalized = driveLetter.Trim().TrimEnd('\\', '/');
        if (normalized.Length == 1) normalized += ":";
        string devicePath = $@"\\.\{normalized}";

        SafeFileHandle handle = NtfsNative.CreateFileW(
            devicePath,
            NtfsNative.GenericRead,
            NtfsNative.FileShareRead | NtfsNative.FileShareWrite | NtfsNative.FileShareDelete,
            0,
            NtfsNative.OpenExisting,
            0,
            0);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (err == NtfsNative.ErrorAccessDenied)
            {
                throw new UnauthorizedAccessException($"Access denied opening NTFS volume '{normalized}' (administrator/SYSTEM required).");
            }

            throw new Win32Exception(err, $"Failed to open NTFS volume '{normalized}' (Win32={err}).");
        }

        return handle;
    }

    // USB hard disks frequently report DRIVE_FIXED. Query the storage bus as well.
    public static bool IsExternal(string drive)
    {
        using var handle = NtfsNative.CreateFileW(@"\\.\" + drive, 0,
            NtfsNative.FileShareRead | NtfsNative.FileShareWrite | NtfsNative.FileShareDelete,
            0, NtfsNative.OpenExisting, 0, 0);
        if (handle.IsInvalid) return false;
        byte* query = stackalloc byte[12];
        new Span<byte>(query, 12).Clear(); // StorageDeviceProperty, PropertyStandardQuery
        byte* descriptor = stackalloc byte[1024];
        if (!NtfsNative.DeviceIoControl(handle, 0x002D1400, query, 12, descriptor, 1024, out int count, 0)
            || count < 32) return false;
        // STORAGE_DEVICE_DESCRIPTOR.RemovableMedia and BusType (USB, SD, MMC).
        return descriptor[10] != 0 || *(uint*)(descriptor + 28) is 7 or 12 or 13;
    }

    public static Guid GetVolumeGuid(string driveRootPath)
    {
        char* buffer = stackalloc char[128];
        if (!NtfsNative.GetVolumeNameForVolumeMountPointW(driveRootPath, buffer, 128))
        {
            return Guid.Empty;
        }

        string volName = new(buffer);
        int openBrace = volName.IndexOf('{');
        int closeBrace = volName.IndexOf('}');
        if (openBrace >= 0 && closeBrace > openBrace &&
            Guid.TryParse(volName.AsSpan(openBrace, closeBrace - openBrace + 1), out Guid guid))
        {
            return guid;
        }

        return Guid.Empty;
    }

    public static ulong GetVolumeRootFrn(string driveRootPath)
    {
        using SafeFileHandle rootHandle = NtfsNative.CreateFileW(
            driveRootPath,
            NtfsNative.FileReadAttributes,
            NtfsNative.FileShareRead | NtfsNative.FileShareWrite | NtfsNative.FileShareDelete,
            0,
            NtfsNative.OpenExisting,
            NtfsNative.FileFlagBackupSemantics,
            0);

        if (rootHandle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == NtfsNative.ErrorAccessDenied)
            {
                throw new UnauthorizedAccessException($"Access denied reading root FRN for '{driveRootPath}'.");
            }

            throw new Win32Exception(err, $"Failed to open root directory '{driveRootPath}' (Win32={err}).");
        }

        if (!NtfsNative.GetFileInformationByHandle(rootHandle, out NtfsNative.ByHandleFileInformation info))
        {
            int err = Marshal.GetLastWin32Error();
            throw new Win32Exception(err, $"GetFileInformationByHandle failed for '{driveRootPath}' (Win32={err}).");
        }

        return ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
    }

    public static (ulong JournalId, long NextUsn) QueryOrCreateUsnJournal(SafeFileHandle volumeHandle)
    {
        NtfsNative.UsnJournalDataV0 journalData = default;
        if (NtfsNative.DeviceIoControl(
                volumeHandle,
                NtfsNative.FsctlQueryUsnJournal,
                null,
                0,
                &journalData,
                sizeof(NtfsNative.UsnJournalDataV0),
                out _,
                0))
        {
            return (journalData.UsnJournalID, journalData.NextUsn);
        }

        int err = Marshal.GetLastWin32Error();
        if (err != NtfsNative.ErrorJournalNotActive)
        {
            throw new Win32Exception(err, $"FSCTL_QUERY_USN_JOURNAL failed (Win32={err}).");
        }

        var createData = new NtfsNative.CreateUsnJournalData
        {
            MaximumSize = 32UL * 1024 * 1024,
            AllocationDelta = 8UL * 1024 * 1024
        };

        if (!NtfsNative.DeviceIoControl(
                volumeHandle,
                NtfsNative.FsctlCreateUsnJournal,
                &createData,
                sizeof(NtfsNative.CreateUsnJournalData),
                null,
                0,
                out _,
                0))
        {
            int createErr = Marshal.GetLastWin32Error();
            throw new Win32Exception(createErr, $"FSCTL_CREATE_USN_JOURNAL failed (Win32={createErr}).");
        }

        if (!NtfsNative.DeviceIoControl(
                volumeHandle,
                NtfsNative.FsctlQueryUsnJournal,
                null,
                0,
                &journalData,
                sizeof(NtfsNative.UsnJournalDataV0),
                out _,
                0))
        {
            int reQueryErr = Marshal.GetLastWin32Error();
            throw new Win32Exception(reQueryErr, $"FSCTL_QUERY_USN_JOURNAL after create failed (Win32={reQueryErr}).");
        }

        return (journalData.UsnJournalID, journalData.NextUsn);
    }

    public static List<RawUsnRecord> EnumerateMft(
        SafeFileHandle volumeHandle,
        long highUsn,
        Action<int>? onProgress,
        CancellationToken cancellationToken)
    {
        var results = new List<RawUsnRecord>(65536);
        byte[] buffer = GC.AllocateUninitializedArray<byte>(IoBufferSize);

        var enumData = new NtfsNative.MftEnumDataV0
        {
            StartFileReferenceNumber = 0,
            LowUsn = 0,
            HighUsn = highUsn
        };

        long lastReportTicks = Stopwatch.GetTimestamp();

        fixed (byte* pBuffer = buffer)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool ok = NtfsNative.DeviceIoControl(
                    volumeHandle,
                    NtfsNative.FsctlEnumUsnData,
                    &enumData,
                    sizeof(NtfsNative.MftEnumDataV0),
                    pBuffer,
                    IoBufferSize,
                    out int bytesReturned,
                    0);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == NtfsNative.ErrorHandleEof)
                    {
                        break;
                    }

                    throw new Win32Exception(err, $"FSCTL_ENUM_USN_DATA failed (Win32={err}).");
                }

                if (bytesReturned <= sizeof(long))
                {
                    break;
                }

                long nextStartFrn = *(long*)pBuffer;
                enumData.StartFileReferenceNumber = unchecked((ulong)nextStartFrn);

                ParseUsnRecords(pBuffer + sizeof(long), bytesReturned - sizeof(long), results);

                if (onProgress is not null && Stopwatch.GetElapsedTime(lastReportTicks).TotalMilliseconds >= 250)
                {
                    lastReportTicks = Stopwatch.GetTimestamp();
                    onProgress(results.Count);
                }
            }
        }

        return results;
    }

    public static List<RawUsnRecord> ReadUsnDelta(
        SafeFileHandle volumeHandle,
        ulong journalId,
        long startUsn,
        out long nextUsn,
        CancellationToken cancellationToken)
    {
        var results = new List<RawUsnRecord>();
        byte[] buffer = GC.AllocateUninitializedArray<byte>(IoBufferSize);
        nextUsn = startUsn;

        var readData = new NtfsNative.ReadUsnJournalDataV0
        {
            StartUsn = startUsn,
            ReasonMask = WatchReasonMask,
            ReturnOnlyOnClose = 1,
            Timeout = 0,
            BytesToWaitFor = 0,
            UsnJournalID = journalId
        };

        fixed (byte* pBuffer = buffer)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool ok = NtfsNative.DeviceIoControl(
                    volumeHandle,
                    NtfsNative.FsctlReadUsnJournal,
                    &readData,
                    sizeof(NtfsNative.ReadUsnJournalDataV0),
                    pBuffer,
                    IoBufferSize,
                    out int bytesReturned,
                    0);

                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err is NtfsNative.ErrorJournalEntryDeleted or NtfsNative.ErrorJournalNotActive)
                    {
                        throw new UsnJournalResetException(err, $"USN Journal reset or wrapped (Win32={err}).");
                    }

                    throw new Win32Exception(err, $"FSCTL_READ_USN_JOURNAL failed (Win32={err}).");
                }

                if (bytesReturned <= sizeof(long))
                {
                    break;
                }

                long returnedNextUsn = *(long*)pBuffer;
                if (returnedNextUsn == readData.StartUsn)
                {
                    break;
                }

                int beforeCount = results.Count;
                ParseUsnRecords(pBuffer + sizeof(long), bytesReturned - sizeof(long), results);
                readData.StartUsn = returnedNextUsn;
                nextUsn = returnedNextUsn;

                if (results.Count == beforeCount && bytesReturned == sizeof(long))
                {
                    break;
                }
            }
        }

        return results;
    }

    private static void ParseUsnRecords(byte* ptr, int length, List<RawUsnRecord> output)
    {
        int offset = 0;
        while (offset + 8 <= length)
        {
            uint recordLen = *(uint*)(ptr + offset);
            if (recordLen == 0 || offset + recordLen > (uint)length)
            {
                break;
            }

            ushort majorVersion = *(ushort*)(ptr + offset + 4);
            if (majorVersion == 2 && recordLen >= (uint)sizeof(NtfsNative.UsnRecordV2Header))
            {
                var header = *(NtfsNative.UsnRecordV2Header*)(ptr + offset);
                string name = new((char*)(ptr + offset + header.FileNameOffset), 0, header.FileNameLength / 2);
                output.Add(new RawUsnRecord(
                    header.FileReferenceNumber,
                    header.ParentFileReferenceNumber,
                    name,
                    header.FileAttributes,
                    header.Reason));
            }
            else if (majorVersion == 3 && recordLen >= (uint)sizeof(NtfsNative.UsnRecordV3Header))
            {
                var header = *(NtfsNative.UsnRecordV3Header*)(ptr + offset);
                string name = new((char*)(ptr + offset + header.FileNameOffset), 0, header.FileNameLength / 2);
                output.Add(new RawUsnRecord(
                    header.FileReferenceNumberLow,
                    header.ParentFileReferenceNumberLow,
                    name,
                    header.FileAttributes,
                    header.Reason));
            }

            offset += (int)recordLen;
        }
    }
}
