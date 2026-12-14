using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Controllers;

public record AccountTrainings(string Id, List<string> Trainings);

[Route("accounts")]
[Permissions(Permissions.Command)]
public class AccountsTrainingController(IUpdateAccountTrainingCommandHandler accountTrainingCommandHandler, IAccountContext accountContext) : ControllerBase
{
    public const int MaxTrainingLookupIds = 200;

    private static readonly ProjectionDefinition<DomainAccount> TrainingFields = Builders<DomainAccount>.Projection.Include(x => x.Trainings);

    [HttpGet("training")]
    public IEnumerable<AccountTrainings> GetAccountTrainings([FromQuery] List<string> ids)
    {
        var wanted = ValidateIds(ids);
        if (wanted.Count == 0)
        {
            return [];
        }

        return accountContext.GetByIds(wanted, TrainingFields).Select(x => new AccountTrainings(x.Id, x.Trainings ?? [])).ToList();
    }

    [HttpPut("{accountId}/training")]
    public Task UpdateAccountTraining([FromRoute] string accountId, [FromBody] List<string> trainingIds)
    {
        return accountTrainingCommandHandler.ExecuteAsync(new UpdateAccountTrainingCommand(accountId, trainingIds));
    }

    [HttpPatch("training")]
    public Task BulkUpdateAccountTraining([FromBody] BulkUpdateAccountTrainingCommand command)
    {
        return accountTrainingCommandHandler.ExecuteAsync(command);
    }

    private static HashSet<string> ValidateIds(List<string> ids)
    {
        var requested = ids ?? [];
        if (requested.Any(x => !ObjectId.TryParse(x, out _)))
        {
            throw new BadRequestException("Every account id must be a 24-character hex ObjectId");
        }

        var wanted = requested.Select(x => ObjectId.Parse(x).ToString()).ToHashSet();
        if (wanted.Count > MaxTrainingLookupIds)
        {
            throw new BadRequestException($"At most {MaxTrainingLookupIds} account ids can be looked up at once");
        }

        return wanted;
    }
}
