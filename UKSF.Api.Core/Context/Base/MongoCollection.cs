using System.Linq.Expressions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core.Models;

namespace UKSF.Api.Core.Context.Base;

public interface IMongoCollection<T> where T : MongoObject
{
    IEnumerable<T> Get();
    IEnumerable<T> Get(Func<T, bool> predicate);

    PagedResult<TOut> GetPaged<TOut>(
        int page,
        int pageSize,
        Func<MongoDB.Driver.IMongoCollection<T>, IAggregateFluent<TOut>> aggregator,
        SortDefinition<TOut> sortDefinition,
        FilterDefinition<TOut> filterDefinition
    );

    PagedResult<T> GetSortedPage(FilterDefinition<T> filter, SortDefinition<T> sort, int page, int pageSize, TimeSpan maxTime);

    List<T> GetByIds(IReadOnlyCollection<string> ids, ProjectionDefinition<T> projection);
    List<T> Find(Expression<Func<T, bool>> filter);
    T GetSingle(string id);
    T GetSingle(Func<T, bool> predicate);
    T FindFirst(Expression<Func<T, bool>> filter, Expression<Func<T, object>> sortDescending = null);
    Task AddAsync(T data);
    Task UpdateAsync(string id, UpdateDefinition<T> update);
    Task UpdateAsync(FilterDefinition<T> filter, UpdateDefinition<T> update);
    Task UpdateManyAsync(Expression<Func<T, bool>> predicate, UpdateDefinition<T> update);
    Task UpsertAsync(FilterDefinition<T> filter, UpdateDefinition<T> update);
    Task<T> FindAndUpdateAsync(FilterDefinition<T> filter, UpdateDefinition<T> update);
    Task<T> FindOneAndUpdateAsync(FilterDefinition<T> filter, PipelineDefinition<T, T> update, FindOneAndUpdateOptions<T> options);
    Task ReplaceAsync(string id, T value);
    Task DeleteAsync(string id);
    Task<T> FindOneAndDeleteAsync(FilterDefinition<T> filter);
    Task DeleteManyAsync(Expression<Func<T, bool>> predicate);
}

public class MongoCollection<T>(IMongoDatabase database, string collectionName) : IMongoCollection<T> where T : MongoObject
{
    public IEnumerable<T> Get()
    {
        return GetCollection().AsQueryable();
    }

    public IEnumerable<T> Get(Func<T, bool> predicate)
    {
        return GetCollection().AsQueryable().Where(predicate);
    }

    public PagedResult<TOut> GetPaged<TOut>(
        int page,
        int pageSize,
        Func<MongoDB.Driver.IMongoCollection<T>, IAggregateFluent<TOut>> aggregator,
        SortDefinition<TOut> sortDefinition,
        FilterDefinition<TOut> filterDefinition
    )
    {
        var countFacet = AggregateFacet.Create("count", PipelineDefinition<TOut, AggregateCountResult>.Create([PipelineStageDefinitionBuilder.Count<TOut>()]));

        var dataFacet = AggregateFacet.Create(
            "data",
            PipelineDefinition<TOut, TOut>.Create(
                [
                    PipelineStageDefinitionBuilder.Sort(sortDefinition),
                    PipelineStageDefinitionBuilder.Skip<TOut>((page - 1) * pageSize),
                    PipelineStageDefinitionBuilder.Limit<TOut>(pageSize)
                ]
            )
        );

        var aggregateFluent = aggregator(GetCollection());
        var filter = aggregateFluent.Match(filterDefinition);
        var facets = filter.Facet(countFacet, dataFacet).First().Facets;
        var count = (int)(facets.First(x => x.Name == "count").Output<AggregateCountResult>().FirstOrDefault()?.Count ?? 0);
        var data = facets.First(x => x.Name == "data").Output<TOut>();

        return new PagedResult<TOut>(count, data);
    }

    public PagedResult<T> GetSortedPage(FilterDefinition<T> filter, SortDefinition<T> sort, int page, int pageSize, TimeSpan maxTime)
    {
        var countFacet = AggregateFacet.Create("count", PipelineDefinition<T, AggregateCountResult>.Create([PipelineStageDefinitionBuilder.Count<T>()]));
        var dataFacet = AggregateFacet.Create(
            "data",
            PipelineDefinition<T, T>.Create([PipelineStageDefinitionBuilder.Skip<T>((page - 1) * pageSize), PipelineStageDefinitionBuilder.Limit<T>(pageSize)])
        );

        var facets = GetCollection().Aggregate(new AggregateOptions { MaxTime = maxTime }).Match(filter).Sort(sort).Facet(countFacet, dataFacet).First().Facets;
        var count = (int)(facets.First(x => x.Name == "count").Output<AggregateCountResult>().FirstOrDefault()?.Count ?? 0);
        return new PagedResult<T>(count, facets.First(x => x.Name == "data").Output<T>());
    }

    public List<T> GetByIds(IReadOnlyCollection<string> ids, ProjectionDefinition<T> projection)
    {
        return GetCollection().Find(Builders<T>.Filter.In(x => x.Id, ids)).Project<T>(projection).ToList();
    }

    public List<T> Find(Expression<Func<T, bool>> filter)
    {
        return GetCollection().Find(filter).ToList();
    }

    public T GetSingle(string id)
    {
        return GetCollection().FindSync(Builders<T>.Filter.Eq(x => x.Id, id)).FirstOrDefault();
    }

    public T FindFirst(Expression<Func<T, bool>> filter, Expression<Func<T, object>> sortDescending = null)
    {
        var query = GetCollection().Find(filter);
        return (sortDescending is null ? query : query.SortByDescending(sortDescending)).Limit(1).FirstOrDefault();
    }

    public T GetSingle(Func<T, bool> predicate)
    {
        return GetCollection().AsQueryable().AsEnumerable().FirstOrDefault(predicate);
    }

    public async Task AddAsync(T data)
    {
        await GetCollection().InsertOneAsync(data);
    }

    public async Task UpdateAsync(string id, UpdateDefinition<T> update)
    {
        await GetCollection().UpdateOneAsync(Builders<T>.Filter.Eq(x => x.Id, id), update);
    }

    public async Task UpdateAsync(FilterDefinition<T> filter, UpdateDefinition<T> update)
    {
        await GetCollection().UpdateOneAsync(filter, update);
    }

    public async Task UpdateManyAsync(Expression<Func<T, bool>> predicate, UpdateDefinition<T> update)
    {
        await GetCollection().UpdateManyAsync(Builders<T>.Filter.In(x => x.Id, IdsMatchingIncludingUnstoredDefaults(predicate)), update);
    }

    private IEnumerable<string> IdsMatchingIncludingUnstoredDefaults(Expression<Func<T, bool>> predicate)
    {
        return Get(predicate.Compile()).Select(x => x.Id);
    }

    public async Task UpsertAsync(FilterDefinition<T> filter, UpdateDefinition<T> update)
    {
        await GetCollection().UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true });
    }

    public Task<T> FindAndUpdateAsync(FilterDefinition<T> filter, UpdateDefinition<T> update)
    {
        return GetCollection().FindOneAndUpdateAsync(filter, update);
    }

    public Task<T> FindOneAndUpdateAsync(FilterDefinition<T> filter, PipelineDefinition<T, T> update, FindOneAndUpdateOptions<T> options)
    {
        return GetCollection().FindOneAndUpdateAsync(filter, update, options);
    }

    public async Task ReplaceAsync(string id, T value)
    {
        await GetCollection().ReplaceOneAsync(Builders<T>.Filter.Eq(x => x.Id, id), value);
    }

    public async Task DeleteAsync(string id)
    {
        await GetCollection().DeleteOneAsync(Builders<T>.Filter.Eq(x => x.Id, id));
    }

    public Task<T> FindOneAndDeleteAsync(FilterDefinition<T> filter)
    {
        return GetCollection().FindOneAndDeleteAsync(filter);
    }

    public async Task DeleteManyAsync(Expression<Func<T, bool>> predicate)
    {
        await GetCollection().DeleteManyAsync(Builders<T>.Filter.In(x => x.Id, IdsMatchingIncludingUnstoredDefaults(predicate)));
    }

    public async Task AssertCollectionExistsAsync()
    {
        if (!await CollectionExistsAsync())
        {
            await database.CreateCollectionAsync(collectionName);
        }
    }

    private MongoDB.Driver.IMongoCollection<T> GetCollection()
    {
        return database.GetCollection<T>(collectionName);
    }

    private async Task<bool> CollectionExistsAsync()
    {
        return await (await database.ListCollectionsAsync(new ListCollectionsOptions { Filter = new BsonDocument("name", collectionName) })).AnyAsync();
    }
}
