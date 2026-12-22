using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;

namespace UKSF.Api.ArmaServer.DataContext;

public interface IGameServersContext : IMongoContext<DomainGameServer>;

public class GameServersContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus)
    : MongoContext<DomainGameServer>(mongoCollectionFactory, eventBus, "gameServers"), IGameServersContext
{
    public override IEnumerable<DomainGameServer> Get() => base.Get().OrderBy(x => x.Order);

    public override IEnumerable<DomainGameServer> Get(Func<DomainGameServer, bool> predicate) => base.Get(predicate).OrderBy(x => x.Order);
}
