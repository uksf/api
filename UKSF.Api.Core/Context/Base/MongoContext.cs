using System.Linq.Expressions;
using MongoDB.Driver;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using SortDirection = UKSF.Api.Core.Models.SortDirection;

namespace UKSF.Api.Core.Context.Base;

public interface IMongoContext<T> where T : MongoObject
{
    IEnumerable<T> Get();
    IEnumerable<T> Get(Func<T, bool> predicate);

    PagedResult<T> GetPaged(
        int page,
        int pageSize,
        SortDirection sortDirection,
        string sortField,
        IEnumerable<Expression<Func<T, object>>> filterPropertSelectors,
        string filter
    );

    PagedResult<T> GetPaged(
        int page,
        int pageSize,
        SortDirection sortDirection,
        string sortField,
        IEnumerable<Expression<Func<T, object>>> filterPropertySelectors,
        string filter,
        FilterDefinition<T> additionalFilter
    );

    PagedResult<TOut> GetPaged<TOut>(
        int page,
        int pageSize,
        Func<MongoDB.Driver.IMongoCollection<T>, IAggregateFluent<TOut>> aggregator,
        SortDefinition<TOut> sortDefinition,
        FilterDefinition<TOut> filterDefinition
    );

    List<T> GetByIds(IReadOnlyCollection<string> ids, ProjectionDefinition<T> projection);
    T GetSingle(string id);
    T GetSingle(Func<T, bool> predicate);
    T FindFirst(Expression<Func<T, bool>> filter, Expression<Func<T, object>> sortDescending = null);
    Task Add(T item);
    Task Update<TField>(string id, Expression<Func<T, TField>> fieldSelector, TField value);
    Task Update(string id, UpdateDefinition<T> update);
    Task Update(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update);
    Task UpdateMany(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update);
    Task Upsert(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update);
    Task<bool> FindAndUpdate(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update);
    Task Replace(T item);
    Task Delete(string id);
    Task Delete(T item);
    Task DeleteMany(Expression<Func<T, bool>> filterExpression);
    FilterDefinition<TFilter> BuildPagedComplexQuery<TFilter>(string query, Func<string, FilterDefinition<TFilter>> filter);
}

public class MongoContext<T> : MongoContextBase<T>, IMongoContext<T> where T : MongoObject
{
    private readonly IEventBus _eventBus;

    protected MongoContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus, string collectionName) : base(
        mongoCollectionFactory,
        collectionName
    )
    {
        _eventBus = eventBus;
    }

    public override async Task Add(T item)
    {
        await base.Add(item);
        DataAddEvent(item);
    }

    public override async Task Update<TField>(string id, Expression<Func<T, TField>> fieldSelector, TField value)
    {
        await base.Update(id, fieldSelector, value);
        DataUpdateEvent(id);
    }

    public override async Task Update(string id, UpdateDefinition<T> update)
    {
        await base.Update(id, update);
        DataUpdateEvent(id);
    }

    public override async Task Update(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        await base.Update(filterExpression, update);
        var item = GetSingle(filterExpression.Compile());
        if (item is not null)
        {
            DataUpdateEvent(item.Id);
        }
    }

    public override async Task UpdateMany(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        await base.UpdateMany(filterExpression, update);
        foreach (var item in Get(filterExpression.Compile()))
        {
            DataUpdateEvent(item.Id);
        }
    }

    public override async Task Upsert(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        await base.Upsert(filterExpression, update);
        var item = GetSingle(filterExpression.Compile());
        if (item is not null)
        {
            DataUpdateEvent(item.Id);
        }
    }

    public override async Task<bool> FindAndUpdate(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        var matched = await FindAndUpdateDocument(filterExpression, update);
        if (matched is not null)
        {
            DataUpdateEvent(matched.Id);
        }

        return matched is not null;
    }

    public override async Task Replace(T item)
    {
        await base.Replace(item);
        DataUpdateEvent(item.Id);
    }

    public override async Task Delete(string id)
    {
        await base.Delete(id);
        DataDeleteEvent(id);
    }

    public override async Task Delete(T item)
    {
        await base.Delete(item);
        DataDeleteEvent(item.Id);
    }

    public override async Task DeleteMany(Expression<Func<T, bool>> filterExpression)
    {
        var ids = Get(filterExpression.Compile()).Select(x => x.Id).ToList();
        await base.DeleteMany(filterExpression);
        ids.ForEach(DataDeleteEvent);
    }

    private void DataAddEvent(T item)
    {
        DataEvent(EventType.Add, new ContextEventData<T>(string.Empty, item));
    }

    private void DataUpdateEvent(string id)
    {
        DataEvent(EventType.Update, new ContextEventData<T>(id, null));
    }

    private void DataDeleteEvent(string id)
    {
        DataEvent(EventType.Delete, new ContextEventData<T>(id, null));
    }

    protected virtual void DataEvent(EventType eventType, EventData eventData)
    {
        _eventBus.Send(new EventModel(eventType, eventData, $"{CollectionName}.{eventType}"));
    }
}
