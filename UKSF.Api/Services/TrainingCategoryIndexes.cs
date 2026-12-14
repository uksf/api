using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public class TrainingCategoryIndexes(IMongoDatabase database, IUksfLogger logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await database.GetCollection<DomainTrainingCategory>(TrainingCategoriesContext.Collection)
                          .Indexes.CreateOneAsync(
                              new CreateIndexModel<DomainTrainingCategory>(
                                  Builders<DomainTrainingCategory>.IndexKeys.Ascending(x => x.CanonicalName),
                                  new CreateIndexOptions { Name = "ux_canonicalName", Unique = true }
                              ),
                              cancellationToken: cancellationToken
                          );
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Failed to create training category indexes", exception);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
