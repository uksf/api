using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using UKSF.Api.Commands;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;
using UKSF.Api.Mappers;
using UKSF.Api.Queries;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public class UnitsController(
    IAccountContext accountContext,
    IUnitsContext unitsContext,
    IUnitsService unitsService,
    IAssignmentService assignmentService,
    INotificationsService notificationsService,
    IUksfLogger logger,
    IGetUnitTreeQuery getUnitTreeQuery,
    IUnitTreeMapper unitTreeMapper,
    IMedicAttachmentService medicAttachmentService
) : ControllerBase
{
    [HttpGet]
    [Authorize]
    public IEnumerable<DomainUnit> Get([FromQuery] string filter = "", [FromQuery] string accountId = "")
    {
        if (!string.IsNullOrWhiteSpace(accountId))
        {
            var response = filter switch
            {
                "auxiliary" => unitsService.GetSortedUnits(x => x.Branch == UnitBranch.Auxiliary && x.Members.Contains(accountId)),
                "secondary" => unitsService.GetSortedUnits(x => x.Branch == UnitBranch.Secondary && x.Members.Contains(accountId)),
                "available" => unitsService.GetSortedUnits(x => !x.Members.Contains(accountId)),
                _           => unitsService.GetSortedUnits(x => x.Members.Contains(accountId))
            };
            return response;
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            var response = filter switch
            {
                "auxiliary" => unitsService.GetSortedUnits(x => x.Branch == UnitBranch.Auxiliary),
                "secondary" => unitsService.GetSortedUnits(x => x.Branch == UnitBranch.Secondary),
                "combat"    => unitsService.GetSortedUnits(x => x.Branch == UnitBranch.Combat),
                _           => unitsService.GetSortedUnits()
            };
            return response;
        }

        return unitsService.GetSortedUnits();
    }

    [HttpGet("{id}")]
    [Authorize]
    public UnitDto GetSingle([FromRoute] string id)
    {
        return unitsService.GetSingle(id);
    }

    [HttpGet("exists/{check}")]
    [Authorize]
    public bool GetUnitExists([FromRoute] string check, [FromQuery] string id = "")
    {
        if (string.IsNullOrEmpty(check))
        {
            return false;
        }

        var exists = unitsContext.GetSingle(x => (string.IsNullOrEmpty(id) || x.Id != id) &&
                                                 (string.Equals(x.Name, check, StringComparison.InvariantCultureIgnoreCase) ||
                                                  string.Equals(x.Shortname, check, StringComparison.InvariantCultureIgnoreCase) ||
                                                  string.Equals(x.TeamspeakGroup, check, StringComparison.InvariantCultureIgnoreCase) ||
                                                  string.Equals(x.DiscordRoleId, check, StringComparison.InvariantCultureIgnoreCase) ||
                                                  string.Equals(x.Callsign, check, StringComparison.InvariantCultureIgnoreCase))
        ) is not null;
        return exists;
    }

    [HttpGet("tree")]
    [Authorize]
    public async Task<UnitTreeDto> GetTree()
    {
        var combatTree = await getUnitTreeQuery.ExecuteAsync(new GetUnitTreeQueryArgs(UnitBranch.Combat));
        var auxiliaryTree = await getUnitTreeQuery.ExecuteAsync(new GetUnitTreeQueryArgs(UnitBranch.Auxiliary));
        var secondaryTree = await getUnitTreeQuery.ExecuteAsync(new GetUnitTreeQueryArgs(UnitBranch.Secondary));
        return new UnitTreeDto
        {
            CombatNodes = new List<UnitTreeNodeDto> { unitTreeMapper.MapUnitTree(combatTree) },
            AuxiliaryNodes = new List<UnitTreeNodeDto> { unitTreeMapper.MapUnitTree(auxiliaryTree) },
            SecondaryNodes = new List<UnitTreeNodeDto> { unitTreeMapper.MapUnitTree(secondaryTree) }
        };
    }

    [HttpPost]
    [Permissions(Permissions.Command, Permissions.Admin)]
    public Task AddUnit([FromBody] DomainUnit unit) =>
        UnitTopologyGate.Run(async () =>
            {
                var units = unitsContext.Get().ToList();
                UnitTreeRules.RejectAssignedParent(unit.Id, unit.Parent, units);
                UnitTopology.RejectBranch(unit.Branch, units.First(x => x.Id == unit.Parent));
                unit.Name = UniqueNames.Require("unit", unit.Name, units.Where(x => x.Id != unit.Id).Select(x => x.Name));
                await unitsContext.Add(unit);
                logger.LogAudit($"New unit added: '{unit}'");
            }
        );

    [HttpPut("{id}")]
    [Permissions(Permissions.Command, Permissions.Admin)]
    public Task EditUnit([FromRoute] string id, [FromBody] DomainUnit unit, [FromServices] IUpdateUnitCommandHandler handler)
    {
        return handler.ExecuteAsync(new UpdateUnitCommand(id, unit));
    }

    [HttpDelete("{id}")]
    [Permissions(Permissions.Command, Permissions.Admin)]
    public Task DeleteUnit([FromRoute] string id) =>
        UnitTopologyGate.Run(async () =>
            {
                var unit = unitsContext.GetSingle(id);
                UnitTreeRules.RejectDeletion(unit, unitsContext.Get());
                logger.LogAudit($"Unit deleted '{unit.Name}'");
                foreach (var attached in accountContext.Get(x => x.AttachedTroop == unit.Id))
                {
                    await medicAttachmentService.SeverAttachment(attached.Id, "troop deleted");
                }

                foreach (var account in accountContext.Get(x => x.UnitAssignment == unit.Name))
                {
                    var notification = await assignmentService.UpdateUnitRankAndRole(account.Id, "Reserves", reason: $"{unit.Name} was deleted");
                    notificationsService.Add(notification);
                }

                await unitsContext.Delete(id);
            }
        );

    [HttpPatch("{id}/parent")]
    [Permissions(Permissions.Admin)]
    public Task UpdateParent([FromRoute] string id, [FromBody] UnitUpdateParentRequest unitUpdate) =>
        UnitTopologyGate.Run(async () =>
            {
                var units = unitsContext.Get().ToList();
                var unit = units.FirstOrDefault(x => x.Id == id);
                var parentUnit = units.FirstOrDefault(x => x.Id == unitUpdate.ParentId) ?? throw new BadRequestException("Unit not found");
                UnitTreeRules.RejectParentChange(unit, parentUnit.Id, units);
                if (unit.Parent == parentUnit.Id)
                {
                    return;
                }

                var siblings = UnitTopology.Siblings(units, parentUnit.Id, unit.Id);
                UnitTopology.RejectIndex(unitUpdate.Index, siblings.Count);
                await unitsContext.Update(id, x => x.Parent, parentUnit.Id);
                if (unit.Branch != parentUnit.Branch)
                {
                    await unitsContext.Update(id, x => x.Branch, parentUnit.Branch);
                    await UnitTopology.WriteBranch(unitsContext, UnitTopology.Descendants(units, id), parentUnit.Branch);
                }

                siblings.Insert(unitUpdate.Index, unit);
                await UnitTopology.WriteOrders(unitsContext, siblings);

                unit = unitsContext.GetSingle(unit.Id);
                foreach (var accountId in unitsService.GetAllChildren(unit, true).SelectMany(x => x.Members))
                {
                    assignmentService.UpdateGroupsAndRoles(accountId);
                }
            }
        );

    [HttpPatch("{id}/order")]
    [Permissions(Permissions.Admin)]
    public Task UpdateSortOrder([FromRoute] string id, [FromBody] UnitUpdateOrderRequest unitUpdate) =>
        UnitTopologyGate.Run(async () =>
            {
                var units = unitsContext.Get().ToList();
                var unit = units.FirstOrDefault(x => x.Id == id);
                var parentUnit = units.First(x => x.Id == unit.Parent);
                var siblings = UnitTopology.Siblings(units, parentUnit.Id, unit.Id);
                UnitTopology.RejectIndex(unitUpdate.Index, siblings.Count);
                siblings.Insert(unitUpdate.Index, unit);
                await UnitTopology.WriteOrders(unitsContext, siblings);
            }
        );

    [HttpGet("chart/{type}")]
    [Authorize]
    public UnitChartNodeDto GetUnitsChart([FromRoute] string type)
    {
        switch (type)
        {
            case "combat":
                var combatRoot = unitsContext.GetSingle(x => x.Parent == ObjectId.Empty.ToString() && x.Branch == UnitBranch.Combat);
                return new UnitChartNodeDto
                {
                    Id = combatRoot.Id,
                    Name = combatRoot.PreferShortname ? combatRoot.Shortname : combatRoot.Name,
                    Members = unitsService.MapUnitMembers(combatRoot),
                    Children = GetUnitChartChildren(combatRoot.Id)
                };
            case "auxiliary":
                var auxiliaryRoot = unitsContext.GetSingle(x => x.Parent == ObjectId.Empty.ToString() && x.Branch == UnitBranch.Auxiliary);
                return new UnitChartNodeDto
                {
                    Id = auxiliaryRoot.Id,
                    Name = auxiliaryRoot.PreferShortname ? auxiliaryRoot.Shortname : auxiliaryRoot.Name,
                    Members = unitsService.MapUnitMembers(auxiliaryRoot),
                    Children = GetUnitChartChildren(auxiliaryRoot.Id)
                };
            case "secondary":
                var secondaryRoot = unitsContext.GetSingle(x => x.Parent == ObjectId.Empty.ToString() && x.Branch == UnitBranch.Secondary);
                return new UnitChartNodeDto
                {
                    Id = secondaryRoot.Id,
                    Name = secondaryRoot.PreferShortname ? secondaryRoot.Shortname : secondaryRoot.Name,
                    Members = unitsService.MapUnitMembers(secondaryRoot),
                    Children = GetUnitChartChildren(secondaryRoot.Id)
                };
            default: throw new BadRequestException("Invalid chart type");
        }
    }

    private IEnumerable<UnitChartNodeDto> GetUnitChartChildren(string parent)
    {
        return unitsContext.Get(x => x.Parent == parent)
                           .Select(unit => new UnitChartNodeDto
                               {
                                   Id = unit.Id,
                                   Name = unit.PreferShortname ? unit.Shortname : unit.Name,
                                   Members = unitsService.MapUnitMembers(unit),
                                   Children = GetUnitChartChildren(unit.Id)
                               }
                           );
    }
}
