using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Context;

public interface IFundingTransactionContext : IMongoContext<DomainFundingTransaction>
{
    IReadOnlyList<DomainFundingTransaction> GetForMonth(string londonMonth);
}

public class FundingTransactionContext : MongoContext<DomainFundingTransaction>, IFundingTransactionContext
{
    public new const string CollectionName = "fundingTransactions";

    private readonly IMongoDatabase _database;

    public FundingTransactionContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IMongoDatabase database) : base(
        mongoCollectionFactory,
        eventBus,
        CollectionName
    )
    {
        _database = database;
    }

    public IReadOnlyList<DomainFundingTransaction> GetForMonth(string londonMonth)
    {
        return _database.GetCollection<DomainFundingTransaction>(CollectionName)
                        .Find(Builders<DomainFundingTransaction>.Filter.Eq(x => x.LondonMonth, londonMonth))
                        .ToList();
    }
}
