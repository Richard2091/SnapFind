using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SnapFind.Service;

public static class PipeSecurityFactory
{
    public static PipeSecurity Create(bool standalone)
    {
        var security = new PipeSecurity();

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        if (standalone)
        {
            // --standalone: grant FullControl ONLY to the launching user SID so the server process
            // can create additional pipe instances (CreateNewInstance) while isolating other users.
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (identity.User is not null)
            {
                security.AddAccessRule(new PipeAccessRule(
                    identity.User,
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
            }
        }
        else
        {
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
        }

        return security;
    }
}
