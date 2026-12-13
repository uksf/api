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
    public async Task Resolve(string id)
    {
        if (commandRequestService.IsRequestApproved(id) || commandRequestService.IsRequestRejected(id))
        {
            var request = commandRequestContext.GetSingle(id);
            switch (request.Type)
            {
                case CommandRequestType.Promotion:
                case CommandRequestType.Demotion: await Rank(request); break;
                case CommandRequestType.Loa:                    await Loa(request); break;
                case CommandRequestType.Discharge:              await Discharge(request); break;
                case CommandRequestType.Role:                   await IndividualRole(request); break;
                case CommandRequestType.ChainOfCommandPosition: await ChainOfCommandPosition(request); break;
                case CommandRequestType.Transfer:
                case CommandRequestType.AuxiliaryTransfer:
                case CommandRequestType.SecondaryTransfer: await Transfer(request); break;
                case CommandRequestType.UnitRemoval:     await UnitRemoval(request); break;
                case CommandRequestType.ReinstateMember: await Reinstate(request); break;
                case CommandRequestType.MedicAttachment: await MedicAttachment(request); break;
                default:                                 throw new BadRequestException($"Request type not recognized: '{request.Type}'");
            }
        }

        await commandRequestsHub.Clients.All.ReceiveRequestUpdate();
    }

    private async Task Rank(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
        {
            var role = HandleRecruitPromotion(request.Recipient, request.Value);
            var notification = await assignmentService.UpdateUnitRankAndRole(request.Recipient, rankString: request.Value, role: role, reason: request.Reason);
            notificationsService.Add(notification);
        }

        await ResolveAndAudit(request);
    }

    private async Task Loa(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
        {
            await loaService.SetLoaState(request.Value, LoaReviewState.Approved);
        }
        else if (commandRequestService.IsRequestRejected(request.Id))
        {
            await loaService.SetLoaState(request.Value, LoaReviewState.Rejected);
        }

        await ResolveAndAudit(request);
    }

    private async Task IndividualRole(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
        {
            var notification = await assignmentService.UpdateUnitRankAndRole(
                request.Recipient,
                role: request.Value == "None" ? AssignmentService.RemoveFlag : request.Value,
                reason: request.Reason
            );
            notificationsService.Add(notification);
        }

        await ResolveAndAudit(request);
    }

    private async Task UnitRemoval(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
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

        await ResolveAndAudit(request);
    }

    private async Task Transfer(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
        {
            var unit = unitsContext.GetSingle(request.Value);
            var notification = await assignmentService.UpdateUnitRankAndRole(request.Recipient, unit.Name, reason: request.Reason);
            notificationsService.Add(notification);
        }

        await ResolveAndAudit(request);
    }

    private async Task Reinstate(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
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

        await ResolveAndAudit(request);
    }

    private async Task MedicAttachment(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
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

        await ResolveAndAudit(request);
    }

    private async Task ResolveAndAudit(DomainCommandRequest request)
    {
        var approved = commandRequestService.IsRequestApproved(request.Id);
        var outcome = approved ? "approved" : "rejected";
        var isOverridden = request.OverriddenState.HasValue && request.OverriddenState.Value != ReviewState.Pending;
        var actorId = isOverridden ? request.OverriddenBy : httpContextService.GetUserId();
        var actorDisplayName = displayNameService.GetDisplayName(actorId);
        var verbClause = isOverridden ? $"overridden to {outcome} by {actorDisplayName}" : $"{outcome} by {actorDisplayName}";
        var isLoa = request.Type == CommandRequestType.Loa;
        var displayFrom = isLoa ? FormatDate(request.DisplayFrom) : request.DisplayFrom;
        var displayValue = isLoa ? FormatDate(request.DisplayValue) : request.DisplayValue;
        var reasonClause = approved && !string.IsNullOrEmpty(request.Reason) ? $" because '{request.Reason}'" : string.Empty;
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
