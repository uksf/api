using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Services;

namespace UKSF.Api.Controllers;

[Permissions(Permissions.Member)]
[Route("trainings")]
public class TrainingsController(
    ITrainingsContext trainingsContext,
    IAccountContext accountContext,
    ITrainingCategoriesService categoriesService,
    IUksfLogger logger
) : ControllerBase
{
    [Authorize]
    [HttpGet]
    public IEnumerable<DomainTraining> GetTrainings()
    {
        return trainingsContext.Get();
    }

    [Authorize]
    [HttpGet("check-unique")]
    public bool CheckUnique([FromQuery] string check, [FromQuery] string ignoreId = null)
    {
        if (string.IsNullOrEmpty(check))
        {
            return true;
        }

        var existingTraining = trainingsContext.GetSingle(x => (string.IsNullOrEmpty(ignoreId) || x.Id != ignoreId) &&
                                                               (x.Name == check || x.ShortName == check || x.TeamspeakGroup == check)
        );
        return existingTraining is null;
    }

    [Permissions(Permissions.Command)]
    [HttpPost]
    public async Task AddTraining([FromBody] DomainTraining training)
    {
        training.CategoryId = null;
        training.Name = UniqueNames.Require("training", training.Name, trainingsContext.Get().Select(x => x.Name));
        await trainingsContext.Add(training);
        logger.LogAudit($"Training added '{training.Name}, {training.ShortName}, {training.TeamspeakGroup}'");
    }

    [Permissions(Permissions.Command)]
    [HttpPatch]
    public async Task<IEnumerable<DomainTraining>> EditTraining([FromBody] DomainTraining training)
    {
        training.Name = UniqueNames.Require("training", training.Name, trainingsContext.Get().Where(x => x.Id != training.Id).Select(x => x.Name));
        var oldTraining = trainingsContext.GetSingle(x => x.Id == training.Id);
        logger.LogAudit(
            $"Training updated from '{oldTraining.Name}, {oldTraining.ShortName}, {oldTraining.TeamspeakGroup}' to '{training.Name}, {training.ShortName}, {training.TeamspeakGroup}'"
        );
        await trainingsContext.Update(
            training.Id,
            Builders<DomainTraining>.Update.Set(x => x.Name, training.Name)
                                    .Set(x => x.ShortName, training.ShortName)
                                    .Set(x => x.TeamspeakGroup, training.TeamspeakGroup)
        );

        return trainingsContext.Get();
    }

    [Permissions(Permissions.Command)]
    [HttpDelete("{trainingId}")]
    public async Task<IEnumerable<DomainTraining>> DeleteTraining([FromRoute] string trainingId)
    {
        var training = trainingsContext.GetSingle(x => x.Id == trainingId);
        logger.LogAudit($"Training deleted '{training.Name}'");
        await trainingsContext.Delete(trainingId);
        await accountContext.UpdateMany(x => x.Trainings.Contains(training.Id), Builders<DomainAccount>.Update.Pull(x => x.Trainings, training.Id));

        return trainingsContext.Get();
    }

    [Permissions(Permissions.Command)]
    [HttpPut("{trainingId}/category")]
    public async Task<IEnumerable<DomainTraining>> SetCategory([FromRoute] string trainingId, [FromBody] JsonElement body)
    {
        await categoriesService.AssignAsync(trainingId, RequestedCategoryId(body));
        return trainingsContext.Get();
    }

    private static string RequestedCategoryId(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("categoryId", out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.Null   => null,
                JsonValueKind.String => value.GetString(),
                _                    => throw new BadRequestException("categoryId must be a category id or null")
            }
            : throw new BadRequestException("categoryId is required");
}
