using System.Linq.Expressions;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;

namespace UKSF.Api.ArmaServer.DataContext;

public interface IDevRunsContext : IMongoContext<DomainDevRun>
{
    Task<bool> UpdateIfMatched(Expression<Func<DomainDevRun, bool>> filter, UpdateDefinition<DomainDevRun> update);

    Task UpdateAllMatched(Expression<Func<DomainDevRun, bool>> filter, UpdateDefinition<DomainDevRun> update);

    DevRunStatusResponse StatusOf(string runId);
}

public class DevRunsContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IMongoDatabase database)
    : MongoContext<DomainDevRun>(mongoCollectionFactory, eventBus, Collection), IDevRunsContext
{
    public const string Collection = "devRuns";
    private const int ResultPreviewLength = 256;

    public async Task<bool> UpdateIfMatched(Expression<Func<DomainDevRun, bool>> filter, UpdateDefinition<DomainDevRun> update)
    {
        var result = await database.GetCollection<DomainDevRun>(Collection).UpdateOneAsync(filter, update);
        return result.MatchedCount > 0;
    }

    public Task UpdateAllMatched(Expression<Func<DomainDevRun, bool>> filter, UpdateDefinition<DomainDevRun> update) =>
        database.GetCollection<DomainDevRun>(Collection).UpdateManyAsync(filter, update);

    public DevRunStatusResponse StatusOf(string runId)
    {
        var status = database.GetCollection<DomainDevRun>(Collection)
                             .Find(x => x.RunId == runId)
                             .Project(x => new DevRunStatusResponse(
                                          x.RunId,
                                          x.Status,
                                          x.StartedAt,
                                          x.CompletedAt,
                                          x.Result.Substring(0, ResultPreviewLength),
                                          x.FailureDetail
                                      )
                             )
                             .FirstOrDefault();
        return status is { ResultPreview: "" } ? status with { ResultPreview = null } : status;
    }
}
