using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Services;
using UKSF.Api.Exceptions;
using UKSF.Api.Models.Request;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public class SteamCodeController(IAccountContext accountContext, ISteamLinkService links, IHttpContextService httpContextService, IUksfLogger logger)
    : ControllerBase
{
    [HttpPost("{steamId}")]
    [Authorize]
    public async Task SteamConnect([FromRoute] string steamId, [FromBody] SteamCodeRequest steamCode)
    {
        var id = httpContextService.GetUserId();
        if (!await links.Consume(steamCode.Code, id, steamId))
        {
            throw new InvalidConfirmationCodeException();
        }

        await accountContext.Update(id, x => x.Steamname, steamId);
        var account = accountContext.GetSingle(id);
        logger.LogAudit($"SteamID updated for {account.Id} to {steamId}");
    }
}
