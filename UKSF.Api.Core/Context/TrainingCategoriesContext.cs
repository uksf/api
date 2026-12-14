using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Core.Context;

public interface ITrainingCategoriesContext : IMongoContext<DomainTrainingCategory>, ICachedMongoContext;

public class TrainingCategoriesContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, IVariablesService variablesService)
    : CachedMongoContext<DomainTrainingCategory>(mongoCollectionFactory, eventBus, variablesService, Collection), ITrainingCategoriesContext
{
    public const string Collection = "trainingCategories";

    protected override IEnumerable<DomainTrainingCategory> OrderCollection(IEnumerable<DomainTrainingCategory> collection)
    {
        return collection.OrderBy(x => x.Name);
    }
}
