using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using UKSF.Api.Core;
using UKSF.Api.Core.Context;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Services;

public class FundingIndexes(IMongoDatabase database, IUksfLogger logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var collection = database.GetCollection<DomainFundingTransaction>(FundingTransactionContext.CollectionName);
            await collection.Indexes.CreateOneAsync(
                new CreateIndexModel<DomainFundingTransaction>(
                    Builders<DomainFundingTransaction>.IndexKeys.Ascending(x => x.TxnId).Ascending(x => x.Status),
                    new CreateIndexOptions { Name = "ix_txnId_status", Unique = true }
                ),
                cancellationToken: cancellationToken
            );
            await collection.Indexes.CreateOneAsync(
                new CreateIndexModel<DomainFundingTransaction>(
                    Builders<DomainFundingTransaction>.IndexKeys.Ascending(x => x.LondonMonth),
                    new CreateIndexOptions { Name = "ix_londonMonth" }
                ),
                cancellationToken: cancellationToken
            );
        }
        catch (Exception exception)
        {
            logger.LogError("Failed to create funding indexes", exception);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
