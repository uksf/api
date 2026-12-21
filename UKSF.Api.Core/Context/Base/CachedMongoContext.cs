using System.Linq.Expressions;
using MongoDB.Driver;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Services;

namespace UKSF.Api.Core.Context.Base;

public class ContextCache<T> where T : MongoObject
{
    private readonly Lock _writeLock = new();
    private List<T> _data = [];
    private volatile bool _dataInitialized;
    public bool DataInitialized => _dataInitialized;
    public List<T> Data => _data;

    public void SetData(IEnumerable<T> newCollection)
    {
        lock (_writeLock)
        {
            var newCache = newCollection.ToList();
            Interlocked.Exchange(ref _data, newCache);
            _dataInitialized = true;
        }
    }

    public void UpdateItem(T item, Func<IEnumerable<T>, IEnumerable<T>> reorder = null)
    {
        lock (_writeLock)
        {
            var newList = new List<T>(_data);
            var index = newList.FindIndex(x => x.Id == item.Id);
            if (index >= 0)
            {
                newList[index] = item;
            }
            else
            {
                newList.Add(item);
            }

            if (reorder is not null)
            {
                newList = reorder(newList).ToList();
            }

            Interlocked.Exchange(ref _data, newList);
        }
    }

    public void RemoveItem(string id)
    {
        lock (_writeLock)
        {
            var newList = new List<T>(_data);
            newList.RemoveAll(x => x.Id == id);
            Interlocked.Exchange(ref _data, newList);
        }
    }
}

public interface ICachedMongoContext
{
    void Refresh();
}

public class CachedMongoContext<T> : MongoContextBase<T>, IMongoContext<T>, ICachedMongoContext where T : MongoObject
{
    private const string UseMemoryDataCacheFeatureKey = "USE_MEMORY_DATA_CACHE";
    private readonly ContextCache<T> _cache = new();
    private readonly IEventBus _eventBus;
    private readonly IVariablesService _variablesService;

    protected CachedMongoContext(
        IMongoCollectionFactory mongoCollectionFactory,
        IEventBus eventBus,
        IVariablesService variablesService,
        string collectionName
    ) : base(mongoCollectionFactory, collectionName)
    {
        _eventBus = eventBus;
        _variablesService = variablesService;
    }

    public void Refresh()
    {
        _cache.SetData(OrderCollection(base.Get()));
    }

    public override IEnumerable<T> Get()
    {
        if (!_cache.DataInitialized)
        {
            Refresh();
        }

        return UseCache() ? _cache.Data : OrderCollection(base.Get());
    }

    public override IEnumerable<T> Get(Func<T, bool> predicate)
    {
        return UseCache() ? Get().Where(predicate) : OrderCollection(base.Get(predicate));
    }

    public override T GetSingle(string id)
    {
        return UseCache() ? Get().FirstOrDefault(x => x.Id == id) : base.GetSingle(id);
    }

    public override T GetSingle(Func<T, bool> predicate)
    {
        return UseCache() ? Get().FirstOrDefault(predicate) : base.GetSingle(predicate);
    }

    public override T FindFirst(Expression<Func<T, bool>> filter, Expression<Func<T, object>> sortDescending = null)
    {
        if (!UseCache())
        {
            return base.FindFirst(filter, sortDescending);
        }

        var matches = Get().Where(filter.Compile());
        return (sortDescending is null ? matches : matches.OrderByDescending(sortDescending.Compile())).FirstOrDefault();
    }

    public override async Task Add(T item)
    {
        await base.Add(item);
        Refresh();
        DataAddEvent(item);
    }

    public override async Task Update<TField>(string id, Expression<Func<T, TField>> fieldSelector, TField value)
    {
        await base.Update(id, fieldSelector, value);
        RefreshSingleItem(id);
        DataUpdateEvent(id);
    }

    public override async Task Update(string id, UpdateDefinition<T> update)
    {
        await base.Update(id, update);
        RefreshSingleItem(id);
        DataUpdateEvent(id);
    }

    public override async Task Update(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        await base.Update(filterExpression, update);
        Refresh();
        var match = GetSingle(filterExpression.Compile());
        if (match is not null)
        {
            DataUpdateEvent(match.Id);
        }
    }

    public override async Task UpdateMany(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        var ids = Get(filterExpression.Compile()).ToList();
        await base.UpdateMany(filterExpression, update);
        Refresh();
        ids.ForEach(x => DataUpdateEvent(x.Id));
    }

    public override async Task Upsert(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        await base.Upsert(filterExpression, update);
        Refresh();
        var match = GetSingle(filterExpression.Compile());
        if (match is not null)
        {
            DataUpdateEvent(match.Id);
        }
    }

    public override async Task<bool> FindAndUpdate(Expression<Func<T, bool>> filterExpression, UpdateDefinition<T> update)
    {
        var matched = await base.FindAndUpdate(filterExpression, update);
        Refresh();
        var match = GetSingle(filterExpression.Compile());
        if (match is not null)
        {
            DataUpdateEvent(match.Id);
        }

        return matched;
    }

    public override async Task Replace(T item)
    {
        await base.Replace(item);
        UpdateCacheItem(item);
        DataUpdateEvent(item.Id);
    }

    public override async Task Delete(string id)
    {
        await base.Delete(id);
        _cache.RemoveItem(id);
        DataDeleteEvent(id);
    }

    public override async Task Delete(T item)
    {
        await base.Delete(item);
        _cache.RemoveItem(item.Id);
        DataDeleteEvent(item.Id);
    }

    public override async Task DeleteMany(Expression<Func<T, bool>> filterExpression)
    {
        var ids = Get(filterExpression.Compile()).ToList();
        await base.DeleteMany(filterExpression);
        Refresh();
        ids.ForEach(x => DataDeleteEvent(x.Id));
    }

    protected virtual IEnumerable<T> OrderCollection(IEnumerable<T> collection)
    {
        return collection;
    }

    private void RefreshSingleItem(string id)
    {
        var updated = base.GetSingle(id);
        if (updated is not null)
        {
            UpdateCacheItem(updated);
        }
        else
        {
            _cache.RemoveItem(id);
        }
    }

    private void UpdateCacheItem(T item)
    {
        _cache.UpdateItem(item, OrderCollection);
    }

    private bool UseCache()
    {
        return _variablesService.GetFeatureState(UseMemoryDataCacheFeatureKey);
    }

    private void DataAddEvent(T item)
    {
        DataEvent(EventType.Add, new ContextEventData<T>(string.Empty, item));
    }

    protected void RefreshUpdated(string id)
    {
        RefreshSingleItem(id);
        DataUpdateEvent(id);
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
