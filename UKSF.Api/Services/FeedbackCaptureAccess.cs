using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Services;

public static class FeedbackCaptureAccess
{
    public static string RealAccountId(IHttpContextService http)
    {
        if (!http.IsUserAuthenticated())
        {
            throw new UnauthorizedException();
        }

        var impersonator = http.GetImpersonatingUserId();
        if (!string.IsNullOrEmpty(impersonator))
        {
            if (http.HasImpersonationExpired())
            {
                throw new UnauthorizedException("Impersonation session expired");
            }

            return impersonator;
        }

        var accountId = http.GetUserId();
        if (string.IsNullOrEmpty(accountId))
        {
            throw new UnauthorizedException();
        }

        return accountId;
    }

    public static bool MayCapture(IVariablesService variables, string accountId)
    {
        if (string.IsNullOrEmpty(accountId))
        {
            return false;
        }

        var ids = variables.GetVariable(FeedbackCaptureLimits.AccountIdsVariable).AsArrayWithDefault();
        return ids.Any(id => !string.IsNullOrWhiteSpace(id) && id.Trim() == accountId);
    }

    public static void Require(IVariablesService variables, string accountId)
    {
        if (!MayCapture(variables, accountId))
        {
            throw new AccessDeniedException();
        }
    }
}
