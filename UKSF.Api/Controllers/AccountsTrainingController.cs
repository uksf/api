using Microsoft.AspNetCore.Mvc;
using UKSF.Api.Core;
using UKSF.Api.Core.Commands;
using UKSF.Api.Core.Context;

namespace UKSF.Api.Controllers;

public record AccountTrainings(string Id, List<string> Trainings);

[Route("accounts")]
[Permissions(Permissions.Command)]
public class AccountsTrainingController(IUpdateAccountTrainingCommandHandler accountTrainingCommandHandler, IAccountContext accountContext) : ControllerBase
{
    [HttpGet("training")]
    public IEnumerable<AccountTrainings> GetAccountTrainings([FromQuery] List<string> ids)
    {
        var wanted = ids.ToHashSet();
        return accountContext.Get(x => wanted.Contains(x.Id)).Select(x => new AccountTrainings(x.Id, x.Trainings ?? [])).ToList();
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
}
