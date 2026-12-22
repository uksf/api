using MongoDB.Bson;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Services;

internal static class ChainOfCommandResolver
{
    public static HashSet<string> ResolveChain(
        IUnitsContext unitsContext,
        IHttpContextService httpContextService,
        ChainOfCommandMode mode,
        string recipient,
        DomainUnit start,
        DomainUnit target
    )
    {
        var chain = ResolveMode(unitsContext, httpContextService, mode, start, target).Where(x => x != recipient).ToHashSet();
        chain.CleanHashset();

        if (chain.Count == 0 && mode != ChainOfCommandMode.Next_Commander && mode != ChainOfCommandMode.Next_Commander_Exclude_Self)
        {
            chain = GetNextCommander(unitsContext, start).Where(x => x != recipient).ToHashSet();
            chain.CleanHashset();
        }

        if (chain.Count == 0)
        {
            chain.Add(GetCommander(GetCombatRoot(unitsContext)));
            chain.CleanHashset();
        }

        if (chain.Count == 0)
        {
            foreach (var unit in unitsContext.Get(x => x.Parent == GetCombatRoot(unitsContext).Id)
                                             .Where(unit => UnitHasCommander(unit) && GetCommander(unit) != recipient))
            {
                chain.Add(GetCommander(unit));
            }

            chain.CleanHashset();
        }

        if (chain.Count == 0)
        {
            chain.UnionWith(GetPersonnel(unitsContext));
            chain.CleanHashset();
        }

        return chain;
    }

    public static IEnumerable<DomainUnit> GetAllChildren(IUnitsContext unitsContext, DomainUnit parent, bool includeParent = false)
    {
        if (parent == null)
        {
            return new List<DomainUnit>();
        }

        var children = includeParent ? [parent] : new List<DomainUnit>();
        foreach (var unit in unitsContext.Get(x => x.Parent == parent.Id))
        {
            children.Add(unit);
            children.AddRange(GetAllChildren(unitsContext, unit));
        }

        return children;
    }

    private static IEnumerable<string> ResolveMode(
        IUnitsContext unitsContext,
        IHttpContextService httpContextService,
        ChainOfCommandMode mode,
        DomainUnit start,
        DomainUnit target
    )
    {
        return mode switch
        {
            ChainOfCommandMode.Full                           => Full(unitsContext, start),
            ChainOfCommandMode.Next_Commander                 => GetNextCommander(unitsContext, start),
            ChainOfCommandMode.Next_Commander_Exclude_Self    => GetNextCommanderExcludeSelf(unitsContext, httpContextService, start),
            ChainOfCommandMode.Commander_And_One_Above        => CommanderAndOneAbove(unitsContext, start),
            ChainOfCommandMode.Commander_And_Personnel        => GetCommanderAndPersonnel(unitsContext, start),
            ChainOfCommandMode.Commander_And_Target_Commander => GetCommanderAndTargetCommander(unitsContext, start, target),
            ChainOfCommandMode.Personnel                      => GetPersonnel(unitsContext),
            ChainOfCommandMode.Target_Commander               => GetNextCommander(unitsContext, target),
            _                                                 => throw new InvalidOperationException("Chain of command mode not recognized")
        };
    }

    private static IEnumerable<string> Full(IUnitsContext unitsContext, DomainUnit unit)
    {
        HashSet<string> chain = new();
        while (unit is not null)
        {
            if (UnitHasCommander(unit))
            {
                chain.Add(GetCommander(unit));
            }

            unit = GetParent(unitsContext, unit);
        }

        return chain;
    }

    private static IEnumerable<string> GetNextCommander(IUnitsContext unitsContext, DomainUnit unit)
    {
        return new HashSet<string> { GetNextUnitCommander(unitsContext, unit) };
    }

    private static IEnumerable<string> GetNextCommanderExcludeSelf(IUnitsContext unitsContext, IHttpContextService httpContextService, DomainUnit unit)
    {
        return new HashSet<string> { GetNextUnitCommanderExcludeSelf(unitsContext, httpContextService, unit) };
    }

    private static IEnumerable<string> CommanderAndOneAbove(IUnitsContext unitsContext, DomainUnit unit)
    {
        HashSet<string> chain = new();
        if (unit is not null)
        {
            if (UnitHasCommander(unit))
            {
                chain.Add(GetCommander(unit));
            }

            var parentUnit = GetParent(unitsContext, unit);
            if (parentUnit is not null && UnitHasCommander(parentUnit))
            {
                chain.Add(GetCommander(parentUnit));
            }
        }

        return chain;
    }

    private static IEnumerable<string> GetCommanderAndPersonnel(IUnitsContext unitsContext, DomainUnit unit)
    {
        HashSet<string> chain = new();
        if (UnitHasCommander(unit))
        {
            chain.Add(GetCommander(unit));
        }

        chain.UnionWith(GetPersonnel(unitsContext));
        return chain;
    }

    private static IEnumerable<string> GetPersonnel(IUnitsContext unitsContext)
    {
        var unit = unitsContext.GetSingle(x => x.Shortname == "SR7");
        return unit?.Members.ToHashSet() ?? new HashSet<string>();
    }

    private static IEnumerable<string> GetCommanderAndTargetCommander(IUnitsContext unitsContext, DomainUnit unit, DomainUnit targetUnit)
    {
        return new HashSet<string> { GetNextUnitCommander(unitsContext, unit), GetNextUnitCommander(unitsContext, targetUnit) };
    }

    private static string GetNextUnitCommander(IUnitsContext unitsContext, DomainUnit unit)
    {
        while (unit is not null)
        {
            if (UnitHasCommander(unit))
            {
                return GetCommander(unit);
            }

            unit = GetParent(unitsContext, unit);
        }

        return string.Empty;
    }

    private static string GetNextUnitCommanderExcludeSelf(IUnitsContext unitsContext, IHttpContextService httpContextService, DomainUnit unit)
    {
        while (unit is not null)
        {
            if (UnitHasCommander(unit))
            {
                var commander = GetCommander(unit);
                if (commander != httpContextService.GetUserId())
                {
                    return commander;
                }
            }

            unit = GetParent(unitsContext, unit);
        }

        return string.Empty;
    }

    private static bool UnitHasCommander(DomainUnit unit)
    {
        return unit?.ChainOfCommand?.HasPosition("1iC") ?? false;
    }

    private static string GetCommander(DomainUnit unit)
    {
        return unit?.ChainOfCommand?.First ?? string.Empty;
    }

    private static DomainUnit GetCombatRoot(IUnitsContext unitsContext)
    {
        return unitsContext.GetSingle(x => x.Parent == ObjectId.Empty.ToString() && x.Branch == UnitBranch.Combat);
    }

    private static DomainUnit GetParent(IUnitsContext unitsContext, DomainUnit unit)
    {
        return unit != null && unit.Parent != string.Empty ? unitsContext.GetSingle(x => x.Id == unit.Parent) : null;
    }
}
