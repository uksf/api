using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public class CommandRequestHistoryIndexes(IMongoDatabase database, IUksfLogger logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await database.GetCollection<DomainCommandRequest>(CommandRequestArchiveContext.Collection)
                          .Indexes.CreateOneAsync(
                              new CreateIndexModel<DomainCommandRequest>(
                                  CommandRequestArchiveContext.HistoryIndex,
                                  new CreateIndexOptions { Name = CommandRequestArchiveContext.HistoryIndexName }
                              ),
                              cancellationToken: cancellationToken
                          );
        }
        catch (Exception exception)
        {
            logger.LogError("Failed to create command request history indexes", exception);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
