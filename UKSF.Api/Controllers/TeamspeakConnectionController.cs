using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Commands;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Models.Request;

namespace UKSF.Api.Controllers;

[Route("accounts/{accountId}")]
public class TeamspeakConnectionController(IConnectTeamspeakIdToAccountCommand connectTeamspeakIdToAccountCommand, IHttpContextService httpContextService)
    : ControllerBase
{
    [HttpPost("teamspeak/{teamspeakId}")]
    [Authorize]
    public async Task<IActionResult> ConnectTeamspeakCode([FromRoute] string accountId, [FromRoute] string teamspeakId, [FromBody] TeamspeakCode teamspeakCode)
    {
        if (httpContextService.GetUserId() != accountId)
        {
            throw new AccessDeniedException();
        }

        await connectTeamspeakIdToAccountCommand.ExecuteAsync(accountId, teamspeakId, teamspeakCode.Code);
        return NoContent();
    }
}
