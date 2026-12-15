using MongoDB.Driver;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Models;
using UKSF.Api.Core.Models.Domain;

namespace UKSF.Api.Core.Context;

public interface ICommandRequestArchiveContext : IMongoContext<DomainCommandRequest>
{
    PagedResult<DomainCommandRequest> GetHistoryPage(FilterDefinition<DomainCommandRequest> filter, int page, int pageSize);
}

public class CommandRequestArchiveContext(IMongoCollectionFactory mongoCollectionFactory, IEventBus eventBus)
    : MongoContext<DomainCommandRequest>(mongoCollectionFactory, eventBus, Collection), ICommandRequestArchiveContext
{
    public const string Collection = "commandRequestsArchive";
    public const string HistoryIndexName = "ix_dateCreated_id";
    public static readonly TimeSpan HistoryMaxTime = TimeSpan.FromSeconds(5);

    public static readonly IndexKeysDefinition<DomainCommandRequest> HistoryIndex =
        Builders<DomainCommandRequest>.IndexKeys.Descending(x => x.DateCreated).Descending(x => x.Id);

    private static readonly SortDefinition<DomainCommandRequest> NewestFirst =
        Builders<DomainCommandRequest>.Sort.Descending(x => x.DateCreated).Descending(x => x.Id);

    public PagedResult<DomainCommandRequest> GetHistoryPage(FilterDefinition<DomainCommandRequest> filter, int page, int pageSize)
    {
        return GetSortedPage(filter, NewestFirst, page, pageSize, HistoryMaxTime);
    }
}
