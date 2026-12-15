using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SnapFind.Service;

/// <summary>
/// Builds the Named Pipe DACL (docs/architecture.md §2.1).
/// <list type="bullet">
/// <item>Both modes: LocalSystem + Administrators + the server's own identity get FullControl (needed to create further
/// pipe instances); remote (NETWORK) logons are denied outright.</item>
/// <item><c>--standalone</c>: nobody else — the launching user is the server's own identity.</item>
/// <item><c>--service</c>: AuthenticatedUsers get basic connect (ReadWrite, no CreateNewInstance so they cannot squat
/// on the pipe name). Low IL / AppContainer clients are additionally rejected by <see cref="PipeClientInspector"/>.</item>
/// </list>
/// </summary>
public static class PipeSecurityFactory
{
    public static PipeSecurity Create(bool standalone)
    {
        var security = new PipeSecurity();

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
        {
            if (identity.User is not null)
            {
                security.AddAccessRule(new PipeAccessRule(
                    identity.User,
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
            }
        }

        if (!standalone)
        {
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
        }

        return security;
    }
}
