using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.Core.Tests.Context.Base;

public class TestContext : MongoContext<DomainTestModel>
{
    public TestContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, string collectionName) : base(
        mongoCollectionFactory,
        eventBus,
        collectionName
    ) { }
}
