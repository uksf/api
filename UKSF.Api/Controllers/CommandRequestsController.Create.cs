using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Models.Request;

namespace UKSF.Api.Controllers;

public partial class CommandRequestsController
{
    [HttpPost("Create/rank")]
    [Permissions(Permissions.Command)]
    public async Task CreateRequestRank([FromBody] CreateCommandRequest input)
    {
        var request = input.ToRequest();
        request.Requester = httpContextService.GetUserId();
        request.DisplayValue = request.Value;
        request.DisplayFrom = accountContext.GetSingle(request.Recipient).Rank;
        if (request.DisplayValue == request.DisplayFrom)
        {
            throw new BadRequestException("Ranks are equal");
        }

        var direction = ranksService.IsSuperior(request.DisplayValue, request.DisplayFrom);
        request.Type = string.IsNullOrEmpty(request.DisplayFrom) ? CommandRequestType.Promotion :
            direction                                            ? CommandRequestType.Promotion : CommandRequestType.Demotion;
        if (commandRequestService.DoesEquivalentRequestExist(request))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        await commandRequestService.Add(request);
    }

    [HttpPost("Create/loa")]
    [Permissions(Permissions.Member)]
    public async Task CreateRequestLoa([FromBody] CreateLoaRequest request)
    {
        var now = DateTime.UtcNow;
        if (request.Start <= now.AddDays(-1))
        {
            throw new BadRequestException("Start date cannot be in the past");
        }

        if (request.End <= now)
        {
            throw new BadRequestException("End date cannot be in the past");
        }

        if (request.End <= request.Start)
        {
            throw new BadRequestException("End date cannot be before start date");
        }

        var commandRequest = new DomainCommandRequest
        {
            Recipient = httpContextService.GetUserId(),
            Requester = httpContextService.GetUserId(),
            Reason = request.Reason,
            DisplayFrom = request.Start.ToString("O"),
            DisplayValue = request.End.ToString("O"),
            Type = CommandRequestType.Loa
        };
        if (commandRequestService.DoesEquivalentRequestExist(
                commandRequest,
                x =>
                {
                    var start = DateTime.Parse(x.DisplayFrom);
                    var end = DateTime.Parse(x.DisplayValue);
                    return request.Start >= start && request.End <= end;
                }
            ))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        commandRequest.Value = await loaService.Add(request, commandRequest.Recipient, commandRequest.Reason);
        await commandRequestService.Add(commandRequest, ChainOfCommandMode.Next_Commander_Exclude_Self);
    }

    [HttpPost("Create/discharge")]
    [Permissions(Permissions.Command)]
    public async Task CreateRequestDischarge([FromBody] CreateCommandRequest input)
    {
        var request = input.ToRequest();
        request.Requester = httpContextService.GetUserId();
        request.DisplayValue = "Discharged";
        request.DisplayFrom = "Member";
        request.Type = CommandRequestType.Discharge;
        if (commandRequestService.DoesEquivalentRequestExist(request))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        await commandRequestService.Add(request, ChainOfCommandMode.Commander_And_Personnel);
    }

    [HttpPost("Create/role")]
    [Permissions(Permissions.Command)]
    public async Task CreateRequestIndividualRole([FromBody] CreateCommandRequest input)
    {
        var request = input.ToRequest();
        request.Requester = httpContextService.GetUserId();
        request.DisplayValue = request.Value;
        request.DisplayFrom = accountContext.GetSingle(request.Recipient).RoleAssignment;
        request.Type = CommandRequestType.Role;
        if (commandRequestService.DoesEquivalentRequestExist(request))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        await commandRequestService.Add(request, ChainOfCommandMode.Next_Commander);
    }

    [HttpPost("Create/chainofcommandposition")]
    [Permissions(Permissions.Command)]
    public async Task CreateRequestChainOfCommandPosition([FromBody] CreateCommandRequest input)
    {
        var request = input.ToRequest();
        var unit = unitsContext.GetSingle(request.Value);
        var recipientHasChainOfCommandRole = chainOfCommandService.ChainOfCommandHasMember(unit, request.Recipient);

        if (!recipientHasChainOfCommandRole && request.SecondaryValue == "None")
        {
            throw new BadRequestException(
                $"{displayNameService.GetDisplayName(request.Recipient)} has no chain of command position in {unit.Name}. If you are trying to remove them from the unit, use a Unit Removal request"
            );
        }

        if (request.SecondaryValue != "None" && !unit.Members.Contains(request.Recipient))
        {
            throw new BadRequestException(
                $"{displayNameService.GetDisplayName(request.Recipient)} is not a member of {unit.Name}. They must be a unit member before being assigned to a chain of command position"
            );
        }

        if (request.SecondaryValue != "None" && chainOfCommandService.MemberHasChainOfCommandPosition(request.Recipient, unit, request.SecondaryValue))
        {
            throw new BadRequestException(
                $"{displayNameService.GetDisplayName(request.Recipient)} is already assigned to {request.SecondaryValue} in {unit.Name}"
            );
        }

        request.Requester = httpContextService.GetUserId();
        request.DisplayValue = request.SecondaryValue == "None"
            ? $"Remove chain of command position from {unit.Shortname}"
            : $"{request.SecondaryValue} of {unit.Shortname}";
        if (recipientHasChainOfCommandRole)
        {
            var currentPosition = GetCurrentChainOfCommandPosition(unit, request.Recipient);
            request.DisplayFrom = $"{currentPosition} of {unit.Shortname}";
        }
        else
        {
            request.DisplayFrom = $"Member of {unit.Shortname}";
        }

        request.Type = CommandRequestType.ChainOfCommandPosition;
        if (commandRequestService.DoesEquivalentRequestExist(request))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        await commandRequestService.Add(request);
    }

    private string GetCurrentChainOfCommandPosition(DomainUnit unit, string memberId)
    {
        if (unit.ChainOfCommand?.First == memberId)
        {
            return "1iC";
        }

        if (unit.ChainOfCommand?.Second == memberId)
        {
            return "2iC";
        }

        if (unit.ChainOfCommand?.Third == memberId)
        {
            return "3iC";
        }

        if (unit.ChainOfCommand?.Nco == memberId)
        {
            return "NCOiC";
        }

        return "Member";
    }
}
