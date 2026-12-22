using System.Linq.Expressions;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;

namespace UKSF.Api.ArmaServer.DataContext;

public interface IGameDataExportsContext : IMongoContext<DomainGameDataExport>
{
    Task UpdateAllMatched(Expression<Func<DomainGameDataExport, bool>> filter, UpdateDefinition<DomainGameDataExport> update);
}

public class GameDataExportsContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IMongoDatabase database)
    : MongoContext<DomainGameDataExport>(mongoCollectionFactory, eventBus, Collection), IGameDataExportsContext
{
    public const string Collection = "gameDataExports";

    public Task UpdateAllMatched(Expression<Func<DomainGameDataExport, bool>> filter, UpdateDefinition<DomainGameDataExport> update) =>
        database.GetCollection<DomainGameDataExport>(Collection).UpdateManyAsync(filter, update);
}
