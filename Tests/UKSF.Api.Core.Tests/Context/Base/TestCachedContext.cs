using System.Collections.Generic;
using System.Linq;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.Core.Tests.Context.Base;

public class TestCachedContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IVariablesService variablesService, string collectionName)
    : CachedMongoContext<DomainTestModel>(mongoCollectionFactory, eventBus, variablesService, collectionName);

public class TestOrderedCachedContext(
    IMongoCollectionFactory mongoCollectionFactory,
    IEventBus eventBus,
    IVariablesService variablesService,
    string collectionName
) : CachedMongoContext<DomainTestModel>(mongoCollectionFactory, eventBus, variablesService, collectionName)
{
    protected override IEnumerable<DomainTestModel> OrderCollection(IEnumerable<DomainTestModel> collection)
    {
        return collection.OrderBy(x => x.Name);
    }
}
