using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Context;

public interface IFundingTransactionContext : IMongoContext<DomainFundingTransaction>
{
    IReadOnlyList<DomainFundingTransaction> GetForMonth(string londonMonth);
}

public class FundingTransactionContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus)
    : MongoContext<DomainFundingTransaction>(mongoCollectionFactory, eventBus, CollectionName), IFundingTransactionContext
{
    public new const string CollectionName = "fundingTransactions";

    public IReadOnlyList<DomainFundingTransaction> GetForMonth(string londonMonth)
    {
        return Find(x => x.LondonMonth == londonMonth);
    }
}
