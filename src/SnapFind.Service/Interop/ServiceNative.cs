using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SnapFind.Service.Interop;

/// <summary>
/// Minimal AOT-safe ([LibraryImport]) bindings for SCM hosting and pipe-client token inspection.
/// </summary>
internal static unsafe partial class ServiceNative
{
    // --- Service Control Manager -------------------------------------------------------------

    internal const uint ServiceWin32OwnProcess = 0x00000010;

    internal const uint ServiceStopped = 0x00000001;
    internal const uint ServiceStartPending = 0x00000002;
    internal const uint ServiceStopPending = 0x00000003;
    internal const uint ServiceRunning = 0x00000004;

    internal const uint ServiceAcceptStop = 0x00000001;
    internal const uint ServiceAcceptShutdown = 0x00000004;

    internal const uint ServiceControlStop = 0x00000001;
    internal const uint ServiceControlInterrogate = 0x00000004;
    internal const uint ServiceControlShutdown = 0x00000005;

    internal const uint NoError = 0;
    internal const uint ErrorCallNotImplemented = 120;
    internal const uint ErrorFailedServiceControllerConnect = 1063;
    internal const uint ErrorServiceSpecificError = 1066;

    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceTableEntry
    {
        public char* ServiceName;
        public delegate* unmanaged<uint, char**, void> ServiceProc;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "StartServiceCtrlDispatcherW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool StartServiceCtrlDispatcher(ServiceTableEntry* serviceStartTable);

    [LibraryImport("advapi32.dll", EntryPoint = "RegisterServiceCtrlHandlerExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    internal static partial nint RegisterServiceCtrlHandlerEx(
        string serviceName,
        delegate* unmanaged<uint, uint, void*, void*, uint> handlerProc,
        void* context);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool SetServiceStatus(nint serviceStatusHandle, ServiceStatus* serviceStatus);

    // --- Pipe client process & token ---------------------------------------------------------

    internal const uint ProcessQueryLimitedInformation = 0x1000;
    internal const uint TokenQuery = 0x0008;

    internal const int TokenUserClass = 1;
    internal const int TokenSessionIdClass = 12;
    internal const int TokenIntegrityLevelClass = 25;
    internal const int TokenIsAppContainerClass = 29;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    internal static partial nint OpenProcess(
        uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetTokenInformation(
        nint tokenHandle,
        int tokenInformationClass,
        void* tokenInformation,
        uint tokenInformationLength,
        out uint returnLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CloseHandle(nint handle);
}
