using MongoDB.Driver;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Services;

public interface IChainOfCommandService
{
    HashSet<string> ResolveChain(ChainOfCommandMode mode, string recipient, DomainUnit start, DomainUnit target);
    bool InContextChainOfCommand(string id);
    string GetCommanderPositionName();
    string GetChainOfCommandPositionName(int order);
    int GetChainOfCommandPositionOrder(string positionName);
    Task SetMemberChainOfCommandPosition(string memberId, string unitId, string position = "");
    Task SetMemberChainOfCommandPosition(string memberId, DomainUnit unit, string position = "");
    bool HasChainOfCommandPosition(string unitId, string position);
    bool HasChainOfCommandPosition(DomainUnit unit, string position);
    bool ChainOfCommandHasMember(string unitId, string id);
    bool ChainOfCommandHasMember(DomainUnit unit, string id);
    bool MemberHasChainOfCommandPosition(string id, string unitId, string position);
    bool MemberHasChainOfCommandPosition(string id, DomainUnit unit, string position);
    bool MemberHasAnyChainOfCommandPosition(string id);
    bool MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(string id);
    int GetMemberChainOfCommandOrder(DomainAccount account, DomainUnit unit);
    string GetChainOfCommandPosition(DomainUnit unit, string accountId);
}

public class ChainOfCommandService(IUnitsContext unitsContext, IHttpContextService httpContextService, IAccountService accountService) : IChainOfCommandService
{
    private static readonly Dictionary<int, string> ChainOfCommandPositions = new()
    {
        { 0, "1iC" },
        { 1, "2iC" },
        { 2, "3iC" },
        { 3, "NCOiC" }
    };

    public HashSet<string> ResolveChain(ChainOfCommandMode mode, string recipient, DomainUnit start, DomainUnit target)
    {
        return ChainOfCommandResolver.ResolveChain(unitsContext, httpContextService, mode, recipient, start, target);
    }

    public bool InContextChainOfCommand(string id)
    {
        var contextDomainAccount = accountService.GetUserAccount();
        if (id == contextDomainAccount.Id)
        {
            return true;
        }

        var unit = unitsContext.GetSingle(x => x.Name == contextDomainAccount.UnitAssignment);
        return ChainOfCommandHasMember(unit, contextDomainAccount.Id) &&
               (unit.Members.Contains(id) || ChainOfCommandResolver.GetAllChildren(unitsContext, unit, true).Any(unitChild => unitChild.Members.Contains(id)));
    }

    public string GetCommanderPositionName()
    {
        return GetChainOfCommandPositionName(0);
    }

    public string GetChainOfCommandPositionName(int order)
    {
        return ChainOfCommandPositions.GetValueOrDefault(order, string.Empty);
    }

    public int GetChainOfCommandPositionOrder(string positionName)
    {
        foreach (var (order, name) in ChainOfCommandPositions)
        {
            if (name == positionName)
            {
                return order;
            }
        }

        return int.MaxValue;
    }

    public async Task SetMemberChainOfCommandPosition(string memberId, string unitId, string position = "")
    {
        var unit = unitsContext.GetSingle(x => x.Id == unitId);
        if (unit == null)
        {
            return;
        }

        await SetMemberChainOfCommandPosition(memberId, unit, position);
    }

    public async Task SetMemberChainOfCommandPosition(string memberId, DomainUnit unit, string position = "")
    {
        var updatedChainOfCommand = unit.ChainOfCommand?.Clone() ?? new ChainOfCommand();
        var changed = false;

        if (updatedChainOfCommand.HasMember(memberId))
        {
            updatedChainOfCommand.RemoveMember(memberId);
            changed = true;
        }

        if (!string.IsNullOrEmpty(position))
        {
            updatedChainOfCommand.SetMemberAtPosition(position, memberId);
            changed = true;
        }

        if (changed)
        {
            await unitsContext.Update(unit.Id, Builders<DomainUnit>.Update.Set(x => x.ChainOfCommand, updatedChainOfCommand));
        }
    }

    public bool HasChainOfCommandPosition(string unitId, string position)
    {
        var unit = unitsContext.GetSingle(x => x.Id == unitId);
        return HasChainOfCommandPosition(unit, position);
    }

    public bool HasChainOfCommandPosition(DomainUnit unit, string position)
    {
        return unit?.ChainOfCommand?.HasPosition(position) ?? false;
    }

    public bool ChainOfCommandHasMember(string unitId, string id)
    {
        var unit = unitsContext.GetSingle(x => x.Id == unitId);
        return ChainOfCommandHasMember(unit, id);
    }

    public bool ChainOfCommandHasMember(DomainUnit unit, string id)
    {
        return unit?.ChainOfCommand?.HasMember(id) ?? false;
    }

    public bool MemberHasChainOfCommandPosition(string id, string unitId, string position)
    {
        var unit = unitsContext.GetSingle(x => x.Id == unitId);
        return MemberHasChainOfCommandPosition(id, unit, position);
    }

    public bool MemberHasChainOfCommandPosition(string id, DomainUnit unit, string position)
    {
        return unit?.ChainOfCommand?.GetMemberAtPosition(position) == id;
    }

    public bool MemberHasAnyChainOfCommandPosition(string id)
    {
        return unitsContext.Get().Any(x => ChainOfCommandHasMember(x, id));
    }

    public bool MemberHasChainOfCommandPositionInCombatOrAuxiliaryUnits(string id)
    {
        return unitsContext.Get(x => x.Branch == UnitBranch.Combat || x.Branch == UnitBranch.Auxiliary).Any(x => ChainOfCommandHasMember(x, id));
    }

    public int GetMemberChainOfCommandOrder(DomainAccount account, DomainUnit unit)
    {
        if (ChainOfCommandHasMember(unit, account.Id))
        {
            var assignedPositions = unit.ChainOfCommand.GetAssignedPositions();
            var memberPosition = assignedPositions.FirstOrDefault(x => x.MemberId == account.Id);
            if (!string.IsNullOrEmpty(memberPosition.Position))
            {
                var order = GetChainOfCommandPositionOrder(memberPosition.Position);
                return int.MaxValue - order;
            }
        }

        return -1;
    }

    public string GetChainOfCommandPosition(DomainUnit unit, string accountId)
    {
        var assignedPositions = unit.ChainOfCommand?.GetAssignedPositions();
        var memberPosition = assignedPositions?.FirstOrDefault(x => x.MemberId == accountId);
        return memberPosition?.Position ?? "";
    }
}
