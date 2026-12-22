using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Context;

public interface IConfirmationCodeContext : IMongoContext<DomainConfirmationCode>
{
    Task<DomainConfirmationCode> Take(string id, string value);
}

public class ConfirmationCodeContext : MongoContext<DomainConfirmationCode>, IConfirmationCodeContext
{
    public ConfirmationCodeContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus) : base(
        mongoCollectionFactory,
        eventBus,
        "confirmationCodes"
    ) { }

    public Task<DomainConfirmationCode> Take(string id, string value)
    {
        return FindOneAndDelete(
            Builders<DomainConfirmationCode>.Filter.And(
                Builders<DomainConfirmationCode>.Filter.Eq(x => x.Id, id),
                Builders<DomainConfirmationCode>.Filter.Eq(x => x.Value, value)
            )
        );
    }
}
