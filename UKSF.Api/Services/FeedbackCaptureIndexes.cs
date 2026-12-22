using MongoDB.Driver;
using UKSF.Api.Context;
using UKSF.Api.Core;
using UKSF.Api.Models.Domain;

namespace UKSF.Api.Services;

public class FeedbackCaptureIndexes(IMongoDatabase database, IUksfLogger logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await database.GetCollection<DomainFeedbackCapture>(FeedbackCaptureContext.Collection)
                          .Indexes.CreateOneAsync(
                              new CreateIndexModel<DomainFeedbackCapture>(
                                  Builders<DomainFeedbackCapture>.IndexKeys.Descending(x => x.CreatedAt),
                                  new CreateIndexOptions { Name = "ix_createdAt" }
                              ),
                              cancellationToken: cancellationToken
                          );
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError("Failed to create feedback capture indexes", exception);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
