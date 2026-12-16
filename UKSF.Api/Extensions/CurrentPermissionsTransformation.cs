using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using UKSF.Api.Core.Context;
using UKSF.Api.Services;

namespace UKSF.Api.Extensions;

public class CurrentPermissionsTransformation(IServiceProvider services) : IClaimsTransformation
{
    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return Task.FromResult(principal);
        }

        var id = principal.FindFirst(ClaimTypes.Sid)?.Value;
        if (string.IsNullOrEmpty(id))
        {
            return Task.FromResult(principal);
        }

        var accounts = services.GetService<IAccountContext>();
        var permissions = services.GetService<IPermissionsService>();
        if (accounts is null || permissions is null)
        {
            return Task.FromResult(principal);
        }

        var account = accounts.GetSingle(id);
        if (account is null)
        {
            return Task.FromResult(principal);
        }

        var roles = permissions.GrantPermissions(account) ?? [];
        foreach (var identity in principal.Identities.OfType<ClaimsIdentity>())
        {
            foreach (var claim in identity.FindAll(ClaimTypes.Role).ToList())
            {
                identity.RemoveClaim(claim);
            }

            foreach (var role in roles)
            {
                identity.AddClaim(new Claim(ClaimTypes.Role, role));
            }
        }

        return Task.FromResult(principal);
    }
}
