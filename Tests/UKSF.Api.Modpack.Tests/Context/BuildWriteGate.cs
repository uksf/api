using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading.Tasks;
using MongoDB.Driver;
using UKSF.Api.Core.Models;
using UKSF.Api.Modpack.Models;
using CoreCollection = UKSF.Api.Core.Context.Base.IMongoCollection<UKSF.Api.Modpack.Models.DomainModpackBuild>;
using StoredBuilds = UKSF.Api.Core.Context.Base.MongoCollection<UKSF.Api.Modpack.Models.DomainModpackBuild>;

namespace UKSF.Api.Modpack.Tests.Context;

internal sealed class BuildWriteGate(IMongoDatabase database) : CoreCollection
{
    private readonly StoredBuilds _inner = new(database, "modpackBuilds");
    private int _holds;
    public bool DeleteAfterMatch { get; set; }
    public void HoldFirstWrite() => _holds = 1;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IEnumerable<DomainModpackBuild> Get() => _inner.Get();
    public IEnumerable<DomainModpackBuild> Get(Func<DomainModpackBuild, bool> predicate) => _inner.Get(predicate);
    public DomainModpackBuild GetSingle(string id) => _inner.GetSingle(id);
    public DomainModpackBuild GetSingle(Func<DomainModpackBuild, bool> predicate) => _inner.GetSingle(predicate);

    public DomainModpackBuild FindFirst(
        Expression<Func<DomainModpackBuild, bool>> filter,
        Expression<Func<DomainModpackBuild, object>> sortDescending = null
    ) =>
        _inner.FindFirst(filter, sortDescending);

    public Task AddAsync(DomainModpackBuild data) => _inner.AddAsync(data);

    public async Task UpdateAsync(string id, UpdateDefinition<DomainModpackBuild> update)
    {
        await Hold();
        await _inner.UpdateAsync(id, update);
    }

    public async Task UpdateAsync(FilterDefinition<DomainModpackBuild> filter, UpdateDefinition<DomainModpackBuild> update)
    {
        await Hold();
        await _inner.UpdateAsync(filter, update);
    }

    public async Task<DomainModpackBuild> FindAndUpdateAsync(FilterDefinition<DomainModpackBuild> filter, UpdateDefinition<DomainModpackBuild> update)
    {
        await Hold();
        var matched = await _inner.FindAndUpdateAsync(filter, update);
        if (DeleteAfterMatch && matched is not null)
        {
            await _inner.DeleteAsync(matched.Id);
        }

        return matched;
    }

    public Task DeleteAsync(string id) => _inner.DeleteAsync(id);

    public PagedResult<TOut> GetPaged<TOut>(
        int page,
        int pageSize,
        Func<MongoDB.Driver.IMongoCollection<DomainModpackBuild>, IAggregateFluent<TOut>> aggregator,
        SortDefinition<TOut> sortDefinition,
        FilterDefinition<TOut> filterDefinition
    ) =>
        throw new NotSupportedException(nameof(GetPaged));

    public PagedResult<DomainModpackBuild> GetSortedPage(
        FilterDefinition<DomainModpackBuild> filter,
        SortDefinition<DomainModpackBuild> sort,
        int page,
        int pageSize,
        TimeSpan maxTime
    ) =>
        throw new NotSupportedException(nameof(GetSortedPage));

    public List<DomainModpackBuild> GetByIds(IReadOnlyCollection<string> ids, ProjectionDefinition<DomainModpackBuild> projection) =>
        throw new NotSupportedException(nameof(GetByIds));

    public List<DomainModpackBuild> Find(Expression<Func<DomainModpackBuild, bool>> filter) => throw new NotSupportedException(nameof(Find));

    public Task UpdateManyAsync(Expression<Func<DomainModpackBuild, bool>> predicate, UpdateDefinition<DomainModpackBuild> update) =>
        throw new NotSupportedException(nameof(UpdateManyAsync));

    public Task UpsertAsync(FilterDefinition<DomainModpackBuild> filter, UpdateDefinition<DomainModpackBuild> update) =>
        throw new NotSupportedException(nameof(UpsertAsync));

    public Task<DomainModpackBuild> FindOneAndUpdateAsync(
        FilterDefinition<DomainModpackBuild> filter,
        PipelineDefinition<DomainModpackBuild, DomainModpackBuild> update,
        FindOneAndUpdateOptions<DomainModpackBuild> options
    ) =>
        throw new NotSupportedException(nameof(FindOneAndUpdateAsync));

    public Task ReplaceAsync(string id, DomainModpackBuild value) => throw new NotSupportedException(nameof(ReplaceAsync));

    public Task<DomainModpackBuild> FindOneAndDeleteAsync(FilterDefinition<DomainModpackBuild> filter) =>
        throw new NotSupportedException(nameof(FindOneAndDeleteAsync));

    public Task DeleteManyAsync(Expression<Func<DomainModpackBuild, bool>> predicate) => throw new NotSupportedException(nameof(DeleteManyAsync));

    private async Task Hold()
    {
        if (System.Threading.Interlocked.Decrement(ref _holds) != 0)
        {
            return;
        }

        Entered.TrySetResult();
        await Release.Task;
    }
}
