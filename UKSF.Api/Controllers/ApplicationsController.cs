using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("accounts/{id}/application")]
[Permissions(Permissions.Confirmed)]
public class ApplicationsController(
    IAccountContext accountContext,
    INotificationsService notificationsService,
    IUksfLogger logger,
    IHttpContextService httpContextService
) : ControllerBase
{
    [HttpPost]
    public async Task Post([FromServices] ICreateApplicationCommand createApplicationCommand, [FromRoute] string id, [FromBody] Account account)
    {
        var existing = OwnAccount(id);
        if (existing.Application is not null)
        {
            throw new BadRequestException("An application already exists");
        }

        await createApplicationCommand.ExecuteAsync(id, account);
    }

    [HttpPut]
    public async Task Update([FromRoute] string id, [FromBody] Account account, [FromServices] ICommentThreadAccess access = null)
    {
        var oldAccount = OwnAccount(id);
        if (oldAccount.Application is null || oldAccount.Application.State != ApplicationState.Waiting)
        {
            throw new BadRequestException("This application cannot be edited");
        }

        await accountContext.Update(
            id,
            Builders<DomainAccount>.Update.Set(x => x.ArmaExperience, account.ArmaExperience)
                                   .Set(x => x.UnitsExperience, account.UnitsExperience)
                                   .Set(x => x.Background, account.Background)
                                   .Set(x => x.MilitaryExperience, account.MilitaryExperience)
                                   .Set(x => x.RolePreferences, account.RolePreferences)
                                   .Set(x => x.Reference, account.Reference)
        );

        var actor = $"{oldAccount.Firstname} {oldAccount.Lastname}";
        var recruiterId = oldAccount.Application.Recruiter;
        var threadId = oldAccount.Application.ApplicationCommentThread ?? oldAccount.Application.RecruiterCommentThread;
        if (!string.IsNullOrEmpty(recruiterId) && (access is null || string.IsNullOrEmpty(threadId) || access.CanReadFor(threadId, recruiterId)))
        {
            notificationsService.Add(
                new DomainNotification
                {
                    Owner = recruiterId,
                    Icon = Icons.Application,
                    Message = $"{actor} updated their application",
                    Link = $"/recruitment/{id}",
                    Kind = NotificationKind.Application,
                    Detail = "updated",
                    Actor = actor
                }
            );
        }

        var difference = oldAccount.Changes(accountContext.GetSingle(id));
        logger.LogAudit($"Application updated for {id}: {difference}");
    }

    private DomainAccount OwnAccount(string id)
    {
        if (id != httpContextService.GetUserId())
        {
            throw new AccessDeniedException("You can only change your own application");
        }

        return accountContext.GetSingle(id) ?? throw new BadRequestException("Account not found");
    }
}
