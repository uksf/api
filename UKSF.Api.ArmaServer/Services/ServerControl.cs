using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Services;

public static class ServerControl
{
    public static void RejectIfDisabled(bool disabled, bool admin)
    {
        if (disabled && !admin)
        {
            throw new AccessDeniedException("Server control has been disabled by an admin");
        }
    }
}
