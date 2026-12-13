using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Context;

public interface IFundingTransactionContext : IMongoContext<DomainFundingTransaction>
{
    Task EnsureTxnIndex();
}

public class FundingTransactionContext : MongoContext<DomainFundingTransaction>, IFundingTransactionContext
{
    public const string CollectionName = "fundingTransactions";

    private readonly IMongoDatabase _database;

    public FundingTransactionContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IMongoDatabase database) : base(
        mongoCollectionFactory,
        eventBus,
        CollectionName
    )
    {
        _database = database;
    }

    public Task EnsureTxnIndex()
    {
        var collection = _database.GetCollection<DomainFundingTransaction>(CollectionName);
        var model = new CreateIndexModel<DomainFundingTransaction>(
            Builders<DomainFundingTransaction>.IndexKeys.Ascending(x => x.TxnId).Ascending(x => x.Status),
            new CreateIndexOptions { Name = "ix_txnId_status", Unique = true }
        );
        return collection.Indexes.CreateOneAsync(model);
    }
}
