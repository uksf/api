using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;

namespace UKSF.Api.ArmaServer.DataContext;

public interface ISyntheticOccupancyContext : IMongoContext<DomainSyntheticOccupancy>;

public class SyntheticOccupancyContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus)
    : MongoContext<DomainSyntheticOccupancy>(mongoCollectionFactory, eventBus, "syntheticOccupancy"), ISyntheticOccupancyContext;
