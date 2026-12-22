using Microsoft.AspNetCore.Mvc.Filters;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Filters;

public class FeedbackCaptureAccessFilter(IHttpContextService http, IVariablesService variables) : IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (!FeedbackCaptureAccess.MayCapture(variables, FeedbackCaptureAccess.RealAccountId(http)))
        {
            throw new AccessDeniedException();
        }
    }
}
