using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Signalr.Clients;
using UKSF.Api.Signalr.Hubs;

namespace UKSF.Api.Services;

public interface ICommandRequestCompletionService
{
    Task ApplyCommitted(string id);
    Task NotifyUpdated();
    Task Resolve(string id);
}

public partial class CommandRequestCompletionService(
    IDischargeContext dischargeContext,
    ICommandRequestContext commandRequestContext,
    IAccountContext accountContext,
    IUnitsContext unitsContext,
    ICommandRequestService commandRequestService,
    IAssignmentService assignmentService,
    ILoaService loaService,
    IUnitsService unitsService,
    IHubContext<CommandRequestsHub, ICommandRequestsClient> commandRequestsHub,
    INotificationsService notificationsService,
    IHttpContextService httpContextService,
    IDisplayNameService displayNameService,
    IUksfLogger logger,
    IMedicAttachmentService medicAttachmentService
) : ICommandRequestCompletionService
{
    public async Task ApplyCommitted(string id)
    {
        var request = commandRequestContext.GetSingle(id);
        if (request?.Outcome != null)
        {
            try
            {
                await Apply(request, request.Outcome == ReviewState.Approved);
            }
            catch
            {
                await commandRequestContext.Update(id, Builders<DomainCommandRequest>.Update.Unset(x => x.Outcome));
                throw;
            }
        }
    }

    public Task NotifyUpdated()
    {
        return PublishUpdate();
    }

    public async Task Resolve(string id)
    {
        var approved = commandRequestService.IsRequestApproved(id);
        if ((approved || commandRequestService.IsRequestRejected(id)) && await ClaimOutcome(id, approved))
        {
            try
            {
                await Apply(commandRequestContext.GetSingle(id), approved);
            }
            catch
            {
                await commandRequestContext.Update(id, Builders<DomainCommandRequest>.Update.Unset(x => x.Outcome));
                throw;
            }
        }

        await PublishUpdate();
    }

    private async Task PublishUpdate()
    {
        try
        {
            await commandRequestsHub.Clients.All.ReceiveRequestUpdate();
        }
        catch (Exception exception)
        {
            logger.LogError("Command request update notification failed", exception);
        }
    }

    private async Task Apply(DomainCommandRequest request, bool approved)
    {
        switch (request.Type)
        {
            case CommandRequestType.Promotion:
            case CommandRequestType.Demotion: await Rank(request, approved); break;
            case CommandRequestType.Loa:                    await Loa(request, approved); break;
            case CommandRequestType.Discharge:              await Discharge(request, approved); break;
            case CommandRequestType.Role:                   await IndividualRole(request, approved); break;
            case CommandRequestType.ChainOfCommandPosition: await ChainOfCommandPosition(request, approved); break;
            case CommandRequestType.Transfer:
            case CommandRequestType.AuxiliaryTransfer:
            case CommandRequestType.SecondaryTransfer: await Transfer(request, approved); break;
            case CommandRequestType.UnitRemoval:     await UnitRemoval(request, approved); break;
            case CommandRequestType.ReinstateMember: await Reinstate(request, approved); break;
            case CommandRequestType.MedicAttachment: await MedicAttachment(request, approved); break;
            default:                                 throw new BadRequestException($"Request type not recognized: '{request.Type}'");
        }
    }

    private Task<bool> ClaimOutcome(string id, bool approved)
    {
        var outcome = approved ? ReviewState.Approved : ReviewState.Rejected;
        return commandRequestContext.FindAndUpdate(x => x.Id == id && x.Outcome == null, Builders<DomainCommandRequest>.Update.Set(x => x.Outcome, outcome));
    }

    private async Task Rank(DomainCommandRequest request, bool approved)
    {
        if (approved)
        {
            var role = HandleRecruitPromotion(request.Recipient, request.Value);
            var notification = await assignmentService.UpdateUnitRankAndRole(request.Recipient, rankString: request.Value, role: role, reason: request.Reason);
            notificationsService.Add(notification);
        }

        await ResolveAndAudit(request, approved);
    }

    private async Task Loa(DomainCommandRequest request, bool approved)
    {
        if (approved)
        {
            await loaService.SetLoaState(request.Value, LoaReviewState.Approved);
        }
        else
        {
            await loaService.SetLoaState(request.Value, LoaReviewState.Rejected);
        }

        await ResolveAndAudit(request, approved);
    }

    private async Task IndividualRole(DomainCommandRequest request, bool approved)
    {
        if (approved)
        {
            var notification = await assignmentService.UpdateUnitRankAndRole(
                request.Recipient,
                role: request.Value == "None" ? AssignmentService.RemoveFlag : request.Value,
                reason: request.Reason
            );
            notificationsService.Add(notification);
        }

        await ResolveAndAudit(request, approved);
    }

    private async Task UnitRemoval(DomainCommandRequest request, bool approved)
    {
        if (approved)
        {
            var unit = unitsContext.GetSingle(request.Value);
            await assignmentService.UnassignUnit(request.Recipient, unit.Id);
            var chain = unitsService.GetChainString(unit);
            var message = $"You have been removed from {chain}";
            notificationsService.Add(
                new DomainNotification
                {
                    Owner = request.Recipient,
                    Message = message,
                    Icon = Icons.Demotion,
                    Kind = NotificationKind.AssignmentChanged,
                    Change = new NotificationChange { Unit = chain, UnitAction = NotificationChange.Removed }
                }
            );
        }

        await ResolveAndAudit(request, approved);
    }

    private async Task Transfer(DomainCommandRequest request, bool approved)
    {
        if (approved)
        {
            var unit = unitsContext.GetSingle(request.Value);
            var notification = await assignmentService.UpdateUnitRankAndRole(request.Recipient, unit.Name, reason: request.Reason);
            notificationsService.Add(notification);
        }

        await ResolveAndAudit(request, approved);
    }

    private async Task Reinstate(DomainCommandRequest request, bool approved)
    {
        if (approved)
        {
            var dischargeCollection = dischargeContext.GetSingle(x => x.AccountId == request.Recipient);
            await dischargeContext.Update(dischargeCollection.Id, x => x.Reinstated, true);
            await accountContext.Update(dischargeCollection.AccountId, x => x.MembershipState, MembershipState.Member);
            var notification = await assignmentService.UpdateUnitRankAndRole(
                dischargeCollection.AccountId,
                "Basic Training Unit",
                "Trainee",
                "Recruit",
                "",
                "",
                "your membership was reinstated"
            );
            notificationsService.Add(notification);
        }

        await ResolveAndAudit(request, approved);
    }

    private async Task MedicAttachment(DomainCommandRequest request, bool approved)
    {
        if (approved)
        {
            if (string.IsNullOrEmpty(request.Value))
            {
                await medicAttachmentService.SeverAttachment(request.Recipient, "detached by request");
            }
            else
            {
                var troop = unitsContext.GetSingle(request.Value);
                var troopName = troop?.Name ?? "a troop";
                var message = $"You have been attached as a medic to {troopName}";
                await accountContext.Update(request.Recipient, x => x.AttachedTroop, request.Value);
                notificationsService.Add(
                    new DomainNotification
                    {
                        Owner = request.Recipient,
                        Icon = Icons.MedicAttachment,
                        Message = message,
                        Link = "/units",
                        Kind = NotificationKind.MedicAttachment,
                        Change = new NotificationChange { Troop = troopName, MedicAction = NotificationChange.Attached }
                    }
                );
            }
        }

        await ResolveAndAudit(request, approved);
    }

    private async Task ResolveAndAudit(DomainCommandRequest request, bool approved)
    {
        var outcome = approved ? "approved" : "rejected";
        var isOverridden = request.OverriddenState.HasValue && request.OverriddenState.Value != ReviewState.Pending;
        var actorId = isOverridden ? request.OverriddenBy : httpContextService.GetUserId();
        var actorDisplayName = displayNameService.GetDisplayName(actorId);
        var verbClause = isOverridden ? $"overridden to {outcome} by {actorDisplayName}" : $"{outcome} by {actorDisplayName}";
        var isLoa = request.Type == CommandRequestType.Loa;
        var displayFrom = isLoa ? FormatDate(request.DisplayFrom) : request.DisplayFrom;
        var displayValue = isLoa ? FormatDate(request.DisplayValue) : request.DisplayValue;
        var reasonClause = approved && !string.IsNullOrEmpty(request.Reason) && !ReasonVisibility.IsRestricted(request.Type)
            ? $" because '{request.Reason}'"
            : string.Empty;
        await commandRequestService.ArchiveRequest(request.Id);
        logger.LogAudit($"{request.Type} request {verbClause} for {request.DisplayRecipient} from {displayFrom} to {displayValue}{reasonClause}");
    }

    private string HandleRecruitPromotion(string id, string targetRank)
    {
        var account = accountContext.GetSingle(id);
        return account.Rank == "Recruit" && targetRank is "Private" or "Trooper" ? "Rifleman" : account.RoleAssignment;
    }

    private static string FormatDate(string input)
    {
        return DateTime.TryParse(input, out var date) ? $"{date:dd MMM yyyy}" : input;
    }
}
