using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public static class UnitTopology
{
    public static void RejectBranch(UnitBranch branch, DomainUnit parent)
    {
        if (parent is not null && branch != parent.Branch)
        {
            throw new BadRequestException("A unit must use its parent's branch");
        }
    }

    public static void RejectIndex(int index, int siblingCount)
    {
        if (index < 0 || index > siblingCount)
        {
            throw new BadRequestException("Unit order is out of range");
        }
    }

    public static List<DomainUnit> Siblings(IEnumerable<DomainUnit> units, string parentId, string exceptId)
    {
        return (units ?? []).Where(x => x.Parent == parentId && x.Id != exceptId).OrderBy(x => x.Order).ThenBy(x => x.Name).ToList();
    }

    public static List<DomainUnit> Descendants(IEnumerable<DomainUnit> units, string unitId)
    {
        var children = (units ?? []).ToLookup(x => x.Parent);
        var pending = new Queue<string>();
        var found = new List<DomainUnit>();
        pending.Enqueue(unitId);
        while (pending.Count > 0)
        {
            foreach (var child in children[pending.Dequeue()])
            {
                found.Add(child);
                pending.Enqueue(child.Id);
            }
        }

        return found;
    }

    public static async Task WriteBranch(IUnitsContext units, IEnumerable<DomainUnit> descendants, UnitBranch branch)
    {
        foreach (var descendant in descendants.Where(x => x.Branch != branch))
        {
            await units.Update(descendant.Id, x => x.Branch, branch);
        }
    }

    public static async Task WriteOrders(IUnitsContext units, IReadOnlyList<DomainUnit> siblings)
    {
        for (var index = 0; index < siblings.Count; index++)
        {
            await units.Update(siblings[index].Id, x => x.Order, index);
        }
    }
}
