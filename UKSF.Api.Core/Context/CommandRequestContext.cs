using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Core.Context;

public interface ICommandRequestContext : IMongoContext<DomainCommandRequest>, ICachedMongoContext
{
    Task<DomainCommandRequest> UpdateIfOpen(string id, PipelineDefinition<DomainCommandRequest, DomainCommandRequest> pipeline);
}

public class CommandRequestContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IVariablesService variablesService)
    : CachedMongoContext<DomainCommandRequest>(mongoCollectionFactory, eventBus, variablesService, "commandRequests"), ICommandRequestContext
{
    public async Task<DomainCommandRequest> UpdateIfOpen(string id, PipelineDefinition<DomainCommandRequest, DomainCommandRequest> pipeline)
    {
        var open = Builders<DomainCommandRequest>.Filter.Eq(x => x.Id, id) & Builders<DomainCommandRequest>.Filter.Eq(x => x.Outcome, null);
        var updated = await FindOneAndUpdate(open, pipeline, new FindOneAndUpdateOptions<DomainCommandRequest> { ReturnDocument = ReturnDocument.After });
        Refresh();
        return updated;
    }
}
