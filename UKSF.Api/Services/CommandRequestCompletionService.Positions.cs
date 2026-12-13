using AvsAnLib;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public partial class CommandRequestCompletionService
{
    private async Task ChainOfCommandPosition(DomainCommandRequest request)
    {
        if (commandRequestService.IsRequestApproved(request.Id))
        {
            if (request.SecondaryValue == "None")
            {
                if (string.IsNullOrEmpty(request.Value))
                {
                    await assignmentService.UnassignAllUnitChainOfCommandPositions(request.Recipient);
                    notificationsService.Add(
                        new DomainNotification
                        {
                            Owner = request.Recipient,
                            Message = "You have been unassigned from all chain of command positions in all units",
                            Detail = "You have been unassigned from all chain of command positions in all units",
                            Icon = Icons.Demotion,
                            Kind = NotificationKind.AssignmentChanged
                        }
                    );
                }
                else
                {
                    var position = await assignmentService.UnassignUnitChainOfCommandPosition(request.Recipient, request.Value);
                    notificationsService.Add(
                        new DomainNotification
                        {
                            Owner = request.Recipient,
                            Message =
                                $"You have been unassigned as {AvsAn.Query(position).Article} {position} in {unitsService.GetChainString(unitsContext.GetSingle(request.Value))}",
                            Detail =
                                $"You have been unassigned as {AvsAn.Query(position).Article} {position} in {unitsService.GetChainString(unitsContext.GetSingle(request.Value))}",
                            Icon = Icons.Demotion,
                            Kind = NotificationKind.AssignmentChanged
                        }
                    );
                }
            }
            else
            {
                await assignmentService.AssignUnitChainOfCommandPosition(request.Recipient, request.Value, request.SecondaryValue);
                notificationsService.Add(
                    new DomainNotification
                    {
                        Owner = request.Recipient,
                        Message =
                            $"You have been assigned as {AvsAn.Query(request.SecondaryValue).Article} {request.SecondaryValue} in {unitsService.GetChainString(unitsContext.GetSingle(request.Value))}",
                        Detail =
                            $"You have been assigned as {AvsAn.Query(request.SecondaryValue).Article} {request.SecondaryValue} in {unitsService.GetChainString(unitsContext.GetSingle(request.Value))}",
                        Icon = Icons.Promotion,
                        Kind = NotificationKind.AssignmentChanged
                    }
                );
            }
        }

        await ResolveAndAudit(request);
    }
}
