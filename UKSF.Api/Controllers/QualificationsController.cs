using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Controllers;

[Route("accounts/{id}/qualifications")]
[Authorize]
public class QualificationsController(
    IQualificationsUpdateCommand qualificationsUpdateCommand,
    IAccountContext accountContext,
    IHttpContextService httpContextService
) : ControllerBase
{
    [HttpGet]
    public Qualifications GetQualifications([FromRoute] string id)
    {
        if (!ObjectId.TryParse(id, out var accountId))
        {
            throw new BadRequestException("Invalid account ID");
        }

        id = accountId.ToString();
        if (httpContextService.GetUserId() != id && !httpContextService.UserHasPermission(Permissions.Command))
        {
            throw new AccessDeniedException();
        }

        var account = accountContext.GetSingle(id) ?? throw new NotFoundException("Account not found");
        return account.Qualifications ?? new Qualifications();
    }

    [HttpPut]
    [Permissions(Permissions.Command)]
    public async Task UpdateQualifications([FromRoute] string id, [FromBody] Qualifications qualifications)
    {
        await qualificationsUpdateCommand.ExecuteAsync(id, qualifications);
    }
}
