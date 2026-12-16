using MongoDB.Bson;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public static class UnitTreeRules
{
    public static bool IsRoot(DomainUnit unit)
    {
        return unit.Parent == ObjectId.Empty.ToString();
    }

    public static void RejectAssignedParent(string unitId, string parentId, IEnumerable<DomainUnit> units)
    {
        var all = (units ?? []).ToList();
        var current = string.IsNullOrEmpty(unitId) ? null : all.FirstOrDefault(x => x.Id == unitId);
        var keepingRoot = current is not null && IsRoot(current) && parentId == current.Parent;
        if (string.IsNullOrEmpty(parentId) || (!keepingRoot && all.All(x => x.Id != parentId)))
        {
            throw new BadRequestException("Unit not found");
        }

        if (!string.IsNullOrEmpty(unitId) && WouldCycle(unitId, parentId, all))
        {
            throw new BadRequestException("That parent would create a cycle");
        }
    }

    public static void RejectParentChange(DomainUnit unit, string parentId, IEnumerable<DomainUnit> units)
    {
        if (unit is null)
        {
            throw new BadRequestException("Unit not found");
        }

        if (IsRoot(unit))
        {
            throw new BadRequestException("A root unit cannot change parent");
        }

        RejectAssignedParent(unit.Id, parentId, units);
    }

    public static void RejectDeletion(DomainUnit unit, IEnumerable<DomainUnit> units)
    {
        if (unit is null)
        {
            throw new BadRequestException("Unit not found");
        }

        if (IsRoot(unit))
        {
            throw new BadRequestException("A root unit cannot be deleted");
        }

        if ((units ?? []).Any(x => x.Parent == unit.Id))
        {
            throw new BadRequestException("A unit with child units cannot be deleted");
        }
    }

    public static bool WouldCycle(string unitId, string parentId, IEnumerable<DomainUnit> units)
    {
        if (unitId == parentId)
        {
            return true;
        }

        var children = units.ToLookup(x => x.Parent);
        var pending = new Queue<string>();
        var seen = new HashSet<string>();
        pending.Enqueue(unitId);
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if (!seen.Add(current))
            {
                continue;
            }

            foreach (var child in children[current])
            {
                if (child.Id == parentId)
                {
                    return true;
                }

                pending.Enqueue(child.Id);
            }
        }

        return false;
    }
}
