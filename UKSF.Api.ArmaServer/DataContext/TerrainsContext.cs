using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;

namespace UKSF.Api.ArmaServer.DataContext;

public interface ITerrainsContext : IMongoContext<DomainTerrain>;

public class TerrainsContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus)
    : MongoContext<DomainTerrain>(mongoCollectionFactory, eventBus, "terrains"), ITerrainsContext;
