using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using SnapFind.Service.Interop;

namespace SnapFind.Service;

/// <summary>Mandatory integrity level RIDs (<c>S-1-16-&lt;rid&gt;</c>).</summary>
public static class IntegrityLevelRids
{
    public const int Untrusted = 0x0000;
    public const int Low = 0x1000;
    public const int Medium = 0x2000;
    public const int MediumPlus = 0x2100;
    public const int High = 0x3000;
    public const int System = 0x4000;
}

public enum ClientRejectReason
{
    None = 0,
    ProcessIdUnavailable = 1,
    TokenUnavailable = 2,
    LowIntegrity = 3,
    AppContainer = 4
}

/// <summary>Security-relevant facts about the process on the other end of a pipe connection.</summary>
public sealed record PipeClientInfo(
    int ProcessId,
    SecurityIdentifier? UserSid,
    int IntegrityRid,
    bool IsAppContainer,
    int SessionId);

public readonly record struct ClientAdmission(bool IsAllowed, ClientRejectReason Reason, PipeClientInfo? Client)
{
    public static ClientAdmission Allow(PipeClientInfo? client) => new(true, ClientRejectReason.None, client);

    public static ClientAdmission Reject(ClientRejectReason reason, PipeClientInfo? client = null) => new(false, reason, client);
}

/// <summary>
/// Pre-handshake admission rule (docs/architecture.md §2.1): reject Low/Untrusted IL and AppContainer clients.
/// </summary>
public static class ClientAdmissionPolicy
{
    public static ClientRejectReason Evaluate(PipeClientInfo client)
    {
        ArgumentNullException.ThrowIfNull(client);

        if (client.IsAppContainer)
        {
            return ClientRejectReason.AppContainer;
        }

        if (client.IntegrityRid < IntegrityLevelRids.Medium)
        {
            return ClientRejectReason.LowIntegrity;
        }

        return ClientRejectReason.None;
    }
}

/// <summary>
/// Resolves the connected client via <c>GetNamedPipeClientProcessId</c> and reads its primary token
/// (integrity level, AppContainer flag, user SID, session). Fails closed: anything unreadable is rejected.
/// </summary>
public static class PipeClientInspector
{
    public static ClientAdmission Verify(NamedPipeServerStream pipe)
    {
        ArgumentNullException.ThrowIfNull(pipe);

        if (!TryGetClientProcessId(pipe, out int processId))
        {
            return ClientAdmission.Reject(ClientRejectReason.ProcessIdUnavailable);
        }

        PipeClientInfo? client = TryInspectProcess(processId);
        if (client is null)
        {
            return ClientAdmission.Reject(ClientRejectReason.TokenUnavailable);
        }

        ClientRejectReason reason = ClientAdmissionPolicy.Evaluate(client);
        return reason == ClientRejectReason.None
            ? ClientAdmission.Allow(client)
            : ClientAdmission.Reject(reason, client);
    }

    public static bool TryGetClientProcessId(NamedPipeServerStream pipe, out int processId)
    {
        ArgumentNullException.ThrowIfNull(pipe);

        processId = 0;
        if (!pipe.IsConnected)
        {
            return false;
        }

        if (!ServiceNative.GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid) || pid == 0)
        {
            return false;
        }

        processId = unchecked((int)pid);
        return true;
    }

    public static PipeClientInfo? TryInspectProcess(int processId)
    {
        if (processId <= 0)
        {
            return null;
        }

        nint process = ServiceNative.OpenProcess(ServiceNative.ProcessQueryLimitedInformation, inheritHandle: false, (uint)processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            if (!ServiceNative.OpenProcessToken(process, ServiceNative.TokenQuery, out nint token) || token == 0)
            {
                return null;
            }

            try
            {
                return TryInspectTokenCore(token, processId);
            }
            finally
            {
                ServiceNative.CloseHandle(token);
            }
        }
        finally
        {
            ServiceNative.CloseHandle(process);
        }
    }

    /// <summary>Reads a token opened with at least <c>TOKEN_QUERY</c>.</summary>
    public static PipeClientInfo? TryInspectToken(SafeHandle token, int processId = 0)
    {
        ArgumentNullException.ThrowIfNull(token);

        bool addedRef = false;
        try
        {
            token.DangerousAddRef(ref addedRef);
            return TryInspectTokenCore(token.DangerousGetHandle(), processId);
        }
        finally
        {
            if (addedRef)
            {
                token.DangerousRelease();
            }
        }
    }

    private static unsafe PipeClientInfo? TryInspectTokenCore(nint token, int processId)
    {
        int? integrityRid = null;
        SecurityIdentifier? integritySid = ReadSidAndAttributes(token, ServiceNative.TokenIntegrityLevelClass);
        if (integritySid is not null)
        {
            integrityRid = ParseLastSubAuthority(integritySid);
        }

        if (integrityRid is null)
        {
            return null;
        }

        uint isAppContainer = 0;
        if (!ServiceNative.GetTokenInformation(token, ServiceNative.TokenIsAppContainerClass, &isAppContainer, sizeof(uint), out _))
        {
            return null;
        }

        uint sessionId = 0;
        if (!ServiceNative.GetTokenInformation(token, ServiceNative.TokenSessionIdClass, &sessionId, sizeof(uint), out _))
        {
            sessionId = uint.MaxValue;
        }

        SecurityIdentifier? user = ReadSidAndAttributes(token, ServiceNative.TokenUserClass);

        return new PipeClientInfo(
            processId,
            user,
            integrityRid.Value,
            isAppContainer != 0,
            unchecked((int)sessionId));
    }

    /// <summary>Reads TOKEN_USER / TOKEN_MANDATORY_LABEL (both start with SID_AND_ATTRIBUTES).</summary>
    private static unsafe SecurityIdentifier? ReadSidAndAttributes(nint token, int infoClass)
    {
        const int StackBufferSize = 256;
        byte* stackBuffer = stackalloc byte[StackBufferSize];

        if (ServiceNative.GetTokenInformation(token, infoClass, stackBuffer, StackBufferSize, out uint needed))
        {
            return new SecurityIdentifier(*(nint*)stackBuffer);
        }

        if (needed == 0 || needed > 64 * 1024)
        {
            return null;
        }

        nint heap = Marshal.AllocHGlobal((int)needed);
        try
        {
            return ServiceNative.GetTokenInformation(token, infoClass, (void*)heap, needed, out _)
                ? new SecurityIdentifier(*(nint*)heap)
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(heap);
        }
    }

    private static int? ParseLastSubAuthority(SecurityIdentifier sid)
    {
        string value = sid.Value;
        int dash = value.LastIndexOf('-');
        return dash >= 0 && uint.TryParse(value.AsSpan(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out uint rid)
            ? unchecked((int)rid)
            : null;
    }
}
