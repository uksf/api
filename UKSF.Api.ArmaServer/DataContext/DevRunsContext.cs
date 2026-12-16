using System.Linq.Expressions;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;

namespace UKSF.Api.ArmaServer.DataContext;

public interface IDevRunsContext : IMongoContext<DomainDevRun>
{
    Task<bool> UpdateIfMatched(Expression<Func<DomainDevRun, bool>> filter, UpdateDefinition<DomainDevRun> update);
}

public class DevRunsContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IMongoDatabase database)
    : MongoContext<DomainDevRun>(mongoCollectionFactory, eventBus, Collection), IDevRunsContext
{
    public const string Collection = "devRuns";

    public async Task<bool> UpdateIfMatched(Expression<Func<DomainDevRun, bool>> filter, UpdateDefinition<DomainDevRun> update)
    {
        var result = await database.GetCollection<DomainDevRun>(Collection).UpdateOneAsync(filter, update);
        return result.MatchedCount > 0;
    }
}
