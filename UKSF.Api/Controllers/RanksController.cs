using System.Threading;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Controllers;

[Route("[controller]")]
public class RanksController(
    IAccountContext accountContext,
    IRanksContext ranksContext,
    IAssignmentService assignmentService,
    INotificationsService notificationsService,
    IUksfLogger logger
) : ControllerBase
{
    private static readonly SemaphoreSlim OrderGate = new(1, 1);

    [HttpGet]
    [Authorize]
    public IEnumerable<DomainRank> GetRanks()
    {
        return ranksContext.Get();
    }

    [HttpGet("{id}")]
    [Authorize]
    public IEnumerable<DomainRank> GetRanks([FromRoute] string id)
    {
        var account = accountContext.GetSingle(id);
        return ranksContext.Get(x => x.Name != account.Rank);
    }

    [HttpPost("{check}")]
    [Authorize]
    public DomainRank CheckRank([FromRoute] string check, [FromBody] DomainRank rank = null)
    {
        if (string.IsNullOrEmpty(check))
        {
            return null;
        }

        if (rank is not null)
        {
            var safeRank = rank;
            return ranksContext.GetSingle(x => x.Id != safeRank.Id && (x.Name == check || x.TeamspeakGroup == check));
        }

        return ranksContext.GetSingle(x => x.Name == check || x.TeamspeakGroup == check);
    }

    [HttpPost("exists")]
    [Authorize]
    public DomainRank CheckRank([FromBody] DomainRank rank)
    {
        return rank == null ? null : ranksContext.GetSingle(x => x.Id != rank.Id && (x.Name == rank.Name || x.TeamspeakGroup == rank.TeamspeakGroup));
    }

    [HttpPost]
    [Permissions(Permissions.Admin)]
    public async Task AddRank([FromBody] DomainRank rank)
    {
        await OrderGate.WaitAsync();
        try
        {
            EnsureUnique(rank);
            var orders = ranksContext.Get().Select(x => x.Order).ToList();
            rank.Order = orders.Count == 0 ? 0 : orders.Max() + 1;
            await ranksContext.Add(rank);
            logger.LogAudit($"Rank added '{rank.Name}, {rank.Abbreviation}, {rank.TeamspeakGroup}'");
        }
        finally
        {
            OrderGate.Release();
        }
    }

    [HttpPatch]
    [Permissions(Permissions.Admin)]
    public async Task<IEnumerable<DomainRank>> EditRank([FromBody] DomainRank rank)
    {
        await OrderGate.WaitAsync();
        try
        {
            EnsureUnique(rank);
            var oldRank = ranksContext.GetSingle(x => x.Id == rank.Id);
            logger.LogAudit(
                $"Rank updated from '{oldRank.Name}, {oldRank.Abbreviation}, {oldRank.TeamspeakGroup}, {oldRank.DiscordRoleId}' to '{rank.Name}, {rank.Abbreviation}, {rank.TeamspeakGroup}, {rank.DiscordRoleId}'"
            );
            await ranksContext.Update(
                rank.Id,
                Builders<DomainRank>.Update.Set(x => x.Name, rank.Name)
                                    .Set(x => x.Abbreviation, rank.Abbreviation)
                                    .Set(x => x.TeamspeakGroup, rank.TeamspeakGroup)
                                    .Set(x => x.DiscordRoleId, rank.DiscordRoleId)
            );
            foreach (var account in accountContext.Get(x => x.Rank == oldRank.Name))
            {
                var notification = await assignmentService.UpdateUnitRankAndRole(
                    account.Id,
                    rankString: rank.Name,
                    reason: $"the '{rank.Name}' rank was updated"
                );
                notificationsService.Add(notification);
            }

            return ranksContext.Get();
        }
        finally
        {
            OrderGate.Release();
        }
    }

    [HttpDelete("{id}")]
    [Permissions(Permissions.Admin)]
    public async Task<IEnumerable<DomainRank>> DeleteRank([FromRoute] string id)
    {
        await OrderGate.WaitAsync();
        try
        {
            var rank = ranksContext.GetSingle(x => x.Id == id);
            logger.LogAudit($"Rank deleted '{rank.Name}'");
            await ranksContext.Delete(id);
            await CompactOrders();
            foreach (var account in accountContext.Get(x => x.Rank == rank.Name))
            {
                var notification = await assignmentService.UpdateUnitRankAndRole(
                    account.Id,
                    rankString: AssignmentService.RemoveFlag,
                    reason: $"the '{rank.Name}' rank was deleted"
                );
                notificationsService.Add(notification);
            }

            return ranksContext.Get();
        }
        finally
        {
            OrderGate.Release();
        }
    }

    [HttpPost("order")]
    [Permissions(Permissions.Admin)]
    public async Task<IEnumerable<DomainRank>> UpdateOrder([FromBody] List<DomainRank> newRankOrder)
    {
        await OrderGate.WaitAsync();
        try
        {
            return await WriteOrder(newRankOrder);
        }
        finally
        {
            OrderGate.Release();
        }
    }

    private async Task<IEnumerable<DomainRank>> WriteOrder(List<DomainRank> newRankOrder)
    {
        var stored = ranksContext.Get().ToList();
        var ids = newRankOrder?.Select(x => x.Id).ToList() ?? [];
        if (ids.Distinct().Count() != ids.Count || !stored.Select(x => x.Id).OrderBy(x => x).SequenceEqual(ids.OrderBy(x => x)))
        {
            throw new BadRequestException("Rank order must include each rank once");
        }

        var byId = stored.ToDictionary(x => x.Id);
        if (newRankOrder.Any(rank => byId[rank.Id].Name != rank.Name))
        {
            throw new BadRequestException("Rank order must include each rank once");
        }

        for (var index = 0; index < newRankOrder.Count; index++)
        {
            var rank = newRankOrder[index];
            if (byId[rank.Id].Order != index)
            {
                await ranksContext.Update(rank.Id, x => x.Order, index);
            }
        }

        return ranksContext.Get();
    }

    private async Task CompactOrders()
    {
        var remaining = ranksContext.Get().OrderBy(x => x.Order).ThenBy(x => x.Name).ToList();
        for (var index = 0; index < remaining.Count; index++)
        {
            if (remaining[index].Order != index)
            {
                await ranksContext.Update(remaining[index].Id, x => x.Order, index);
            }
        }
    }

    private void EnsureUnique(DomainRank rank)
    {
        var name = rank.Name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new BadRequestException("A rank needs a name");
        }

        if (ranksContext.Get()
                        .Any(x => x.Id != rank.Id &&
                                  (string.Equals(x.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase) || x.TeamspeakGroup == rank.TeamspeakGroup)
                        ))
        {
            throw new BadRequestException("That rank name or TeamSpeak group is already in use");
        }

        rank.Name = name;
    }
}
