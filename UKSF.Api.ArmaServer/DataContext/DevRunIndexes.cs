using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.DataContext;

public class DevRunIndexes(IMongoDatabase database, IUksfLogger logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await database.GetCollection<DomainDevRun>(DevRunsContext.Collection)
                          .Indexes.CreateOneAsync(
                              new CreateIndexModel<DomainDevRun>(
                                  Builders<DomainDevRun>.IndexKeys.Ascending(x => x.RunId),
                                  new CreateIndexOptions { Name = "ix_runId" }
                              ),
                              cancellationToken: cancellationToken
                          );
        }
        catch (Exception ex)
        {
            logger.LogError("Failed to create dev run indexes", ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
