using System.Security.Principal;
using FGuard.Core.Contracts;

namespace FGuard.Data;

// Call only while the server is impersonating an authenticated Windows client.
// Without impersonation, return no identity instead of using the service account.
public sealed class ImpersonatedWindowsIdentityProvider : IRequestIdentityProvider
{
    public string? GetAuthenticatedSid()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var identity = WindowsIdentity.GetCurrent(ifImpersonating: true);
        return identity?.IsAuthenticated == true ? identity.User?.Value : null;
    }
}
