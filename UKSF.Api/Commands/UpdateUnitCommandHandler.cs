using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;

namespace UKSF.Api.Commands;

public record UpdateUnitCommand(string UnitId, DomainUnit Unit);

public interface IUpdateUnitCommandHandler
{
    Task ExecuteAsync(UpdateUnitCommand command);
}

public class UpdateUnitCommandHandler(IUnitsContext unitsContext, IUksfLogger logger, IAccountContext accountContext, IEventBus eventBus)
    : IUpdateUnitCommandHandler
{
    public Task ExecuteAsync(UpdateUnitCommand command) =>
        UnitTopologyGate.Run(async () =>
            {
                var oldUnit = unitsContext.GetSingle(x => x.Id == command.UnitId);
                if (oldUnit is null)
                {
                    throw new BadRequestException("Unit not found");
                }

                if (UnitTreeRules.IsRoot(oldUnit) && (command.Unit.Parent != oldUnit.Parent || command.Unit.Branch != oldUnit.Branch))
                {
                    throw new BadRequestException("A root unit cannot change parent or branch");
                }

                var units = unitsContext.Get()?.ToList() ?? [];
                if (command.Unit.Parent != oldUnit.Parent)
                {
                    UnitTreeRules.RejectAssignedParent(oldUnit.Id, command.Unit.Parent, units);
                }

                if (!UnitTreeRules.IsRoot(oldUnit) && (command.Unit.Parent != oldUnit.Parent || command.Unit.Branch != oldUnit.Branch))
                {
                    UnitTopology.RejectBranch(command.Unit.Branch, units.FirstOrDefault(x => x.Id == command.Unit.Parent));
                }

                if (command.Unit.Name != oldUnit.Name)
                {
                    command.Unit.Name = UniqueNames.Require("unit", command.Unit.Name, units.Where(x => x.Id != command.UnitId).Select(x => x.Name));
                }

                var branchChanged = command.Unit.Branch != oldUnit.Branch;
                await unitsContext.Update(
                    command.UnitId,
                    Builders<DomainUnit>.Update.Set(x => x.Name, command.Unit.Name)
                                        .Set(x => x.Shortname, command.Unit.Shortname)
                                        .Set(x => x.Parent, command.Unit.Parent)
                                        .Set(x => x.Branch, command.Unit.Branch)
                                        .Set(x => x.TeamspeakGroup, command.Unit.TeamspeakGroup)
                                        .Set(x => x.DiscordRoleId, command.Unit.DiscordRoleId)
                                        .Set(x => x.Callsign, command.Unit.Callsign)
                                        .Set(x => x.Icon, command.Unit.Icon)
                                        .Set(x => x.PreferShortname, command.Unit.PreferShortname)
                );
                if (branchChanged)
                {
                    await UnitTopology.WriteBranch(unitsContext, UnitTopology.Descendants(units, command.UnitId), command.Unit.Branch);
                }

                var updatedUnit = unitsContext.GetSingle(command.UnitId);
                logger.LogAudit($"Unit '{command.Unit.Shortname}' updated: {oldUnit.Changes(updatedUnit)}");

                await UpdateAccounts(updatedUnit, oldUnit);
            }
        );

    private async Task UpdateAccounts(DomainUnit unit, DomainUnit oldUnit)
    {
        if (unit.Name != oldUnit.Name)
        {
            foreach (var account in accountContext.Get(x => x.UnitAssignment == oldUnit.Name))
            {
                await accountContext.Update(account.Id, x => x.UnitAssignment, unit.Name);
            }
        }

        if (unit.TeamspeakGroup != oldUnit.TeamspeakGroup || unit.DiscordRoleId != oldUnit.DiscordRoleId)
        {
            foreach (var account in unit.Members.Select(accountContext.GetSingle))
            {
                eventBus.Send(new ContextEventData<DomainAccount>(unit.Id, account), nameof(UpdateUnitCommandHandler));
            }
        }
    }
}
