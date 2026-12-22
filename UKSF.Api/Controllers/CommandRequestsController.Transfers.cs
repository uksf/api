using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Models.Request;

namespace UKSF.Api.Controllers;

public partial class CommandRequestsController
{
    [HttpPost("Create/unitremoval")]
    [Permissions(Permissions.Command)]
    public async Task CreateRequestUnitRemoval([FromBody] CreateCommandRequest input)
    {
        var request = input.ToRequest();
        var removeUnit = unitsContext.GetSingle(request.Value);
        if (removeUnit.Branch == UnitBranch.Combat)
        {
            throw new BadRequestException("To remove from a combat unit, use a Transfer request");
        }

        request.Requester = httpContextService.GetUserId();
        request.DisplayValue = "N/A";
        request.DisplayFrom = removeUnit.Name;
        request.Type = CommandRequestType.UnitRemoval;
        if (commandRequestService.DoesEquivalentRequestExist(request))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        await commandRequestService.Add(request, ChainOfCommandMode.Target_Commander);
    }

    [HttpPost("Create/transfer")]
    [Permissions(Permissions.Command)]
    public async Task CreateRequestTransfer([FromBody] CreateCommandRequest input)
    {
        var request = input.ToRequest();
        var toUnit = unitsContext.GetSingle(request.Value);
        request.Requester = httpContextService.GetUserId();
        request.DisplayValue = toUnit.Name;
        if (toUnit.Branch == UnitBranch.Auxiliary)
        {
            request.DisplayFrom = "N/A";
            request.Type = CommandRequestType.AuxiliaryTransfer;
            if (commandRequestService.DoesEquivalentRequestExist(request))
            {
                throw new BadRequestException("An equivalent request already exists");
            }

            await commandRequestService.Add(request, ChainOfCommandMode.Target_Commander);
        }
        else if (toUnit.Branch == UnitBranch.Secondary)
        {
            request.DisplayFrom = "N/A";
            request.Type = CommandRequestType.SecondaryTransfer;
            if (commandRequestService.DoesEquivalentRequestExist(request))
            {
                throw new BadRequestException("An equivalent request already exists");
            }

            await commandRequestService.Add(request, ChainOfCommandMode.Target_Commander);
        }
        else
        {
            request.DisplayFrom = accountContext.GetSingle(request.Recipient).UnitAssignment;
            request.Type = CommandRequestType.Transfer;
            if (commandRequestService.DoesEquivalentRequestExist(request))
            {
                throw new BadRequestException("An equivalent request already exists");
            }

            await commandRequestService.Add(request, ChainOfCommandMode.Commander_And_Target_Commander);
        }
    }

    [HttpPost("Create/reinstate")]
    [Permissions(Permissions.Command, Permissions.Recruiter, Permissions.Nco)]
    public async Task CreateRequestReinstateMember([FromBody] CreateCommandRequest input)
    {
        var request = input.ToRequest();
        request.Requester = httpContextService.GetUserId();
        request.DisplayValue = "Member";
        request.DisplayFrom = "Discharged";
        request.Type = CommandRequestType.ReinstateMember;
        if (commandRequestService.DoesEquivalentRequestExist(request))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        await commandRequestService.Add(request, ChainOfCommandMode.Personnel);
    }

    [HttpPost("Create/medicattachment")]
    [Permissions(Permissions.Command)]
    public async Task CreateRequestMedicAttachment([FromBody] CreateMedicAttachmentRequest request)
    {
        var sfmVariable = variablesContext.GetSingle("UNIT_ID_SFM");
        if (sfmVariable is null)
        {
            throw new BadRequestException("SFM unit is not configured. The UNIT_ID_SFM variable must be set.");
        }

        var sfmUnit = unitsContext.GetSingle(sfmVariable.AsString());
        if (sfmUnit is null || !sfmUnit.Members.Contains(request.Recipient))
        {
            throw new BadRequestException("Recipient must be an SFM member to receive a medic attachment");
        }

        var recipient = accountContext.GetSingle(request.Recipient);
        var oldTroopId = recipient.AttachedTroop;
        var detaching = string.IsNullOrEmpty(request.TroopId);
        if (detaching && string.IsNullOrEmpty(oldTroopId))
        {
            throw new BadRequestException("Recipient has no medic attachment to remove");
        }

        if (!detaching && request.TroopId == oldTroopId)
        {
            throw new BadRequestException("Recipient is already attached to that troop");
        }

        var newTroop = detaching ? null : unitsContext.GetSingle(request.TroopId);
        if (!detaching && newTroop is null)
        {
            throw new BadRequestException("Target troop not found");
        }

        var commandRequest = new DomainCommandRequest
        {
            Recipient = request.Recipient,
            Requester = httpContextService.GetUserId(),
            Reason = request.Reason,
            Type = CommandRequestType.MedicAttachment,
            Value = request.TroopId ?? string.Empty,
            DisplayValue = detaching ? "Detached" : newTroop.Name,
            DisplayFrom = string.IsNullOrEmpty(oldTroopId) ? "None" : (unitsContext.GetSingle(oldTroopId)?.Name ?? "None")
        };

        if (commandRequestService.DoesEquivalentRequestExist(commandRequest))
        {
            throw new BadRequestException("An equivalent request already exists");
        }

        var reviewers = medicAttachmentService.ResolveAttachmentReviewers(recipient, request.TroopId, oldTroopId);
        await commandRequestService.Add(commandRequest, reviewers);
    }
}
