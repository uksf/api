using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using MongoDB.Bson;
using UKSF.Api.Core.Context;
using UKSF.Api.Services;

namespace UKSF.Api.Extensions;

public static class CurrentPermissionsTransformation
{
    public static Task Validate(TokenValidatedContext context)
    {
        var services = context.HttpContext.RequestServices;
        var id = context.Principal?.FindFirst(ClaimTypes.Sid)?.Value;
        var account = ObjectId.TryParse(id, out _) ? services.GetRequiredService<IAccountContext>().GetSingle(id) : null;
        if (account is null)
        {
            context.Fail("The account is unavailable");
            return Task.CompletedTask;
        }

        var roles = services.GetRequiredService<IPermissionsService>().GrantPermissions(account);
        foreach (var identity in context.Principal.Identities)
        {
            foreach (var claim in identity.FindAll(identity.RoleClaimType).ToList())
            {
                identity.RemoveClaim(claim);
            }

            foreach (var role in roles)
            {
                identity.AddClaim(new Claim(identity.RoleClaimType, role));
            }
        }

        return Task.CompletedTask;
    }
}
