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
                            Icon = Icons.Demotion,
                            Kind = NotificationKind.AssignmentChanged,
                            Change = new NotificationChange { PositionAction = NotificationChange.Cleared }
                        }
                    );
                }
                else
                {
                    var position = await assignmentService.UnassignUnitChainOfCommandPosition(request.Recipient, request.Value);
                    var unit = unitsService.GetChainString(unitsContext.GetSingle(request.Value));
                    var message = $"You have been unassigned as {AvsAn.Query(position).Article} {position} in {unit}";
                    notificationsService.Add(
                        new DomainNotification
                        {
                            Owner = request.Recipient,
                            Message = message,
                            Icon = Icons.Demotion,
                            Kind = NotificationKind.AssignmentChanged,
                            Change = new NotificationChange
                            {
                                Position = position,
                                PositionAction = NotificationChange.Unassigned,
                                Unit = unit
                            }
                        }
                    );
                }
            }
            else
            {
                await assignmentService.AssignUnitChainOfCommandPosition(request.Recipient, request.Value, request.SecondaryValue);
                var unit = unitsService.GetChainString(unitsContext.GetSingle(request.Value));
                var message = $"You have been assigned as {AvsAn.Query(request.SecondaryValue).Article} {request.SecondaryValue} in {unit}";
                notificationsService.Add(
                    new DomainNotification
                    {
                        Owner = request.Recipient,
                        Message = message,
                        Icon = Icons.Promotion,
                        Kind = NotificationKind.AssignmentChanged,
                        Change = new NotificationChange
                        {
                            Position = request.SecondaryValue,
                            PositionAction = NotificationChange.Assigned,
                            Unit = unit
                        }
                    }
                );
            }
        }

        await ResolveAndAudit(request);
    }
}
