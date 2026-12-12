using System.Linq.Expressions;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.Core.Context.Base;

namespace UKSF.Api.ArmaServer.DataContext;

public interface IPersistenceSessionsContext : IMongoContext<DomainPersistenceSession>
{
    Task<bool> SaveIfNewer(DomainPersistenceSession session, string sessionId);
    Task<SaveCommitResult> CommitReceipt(DomainPersistenceSession session, string sessionId, string saveId, string sha256, int serverPort);
}

public class PersistenceSessionsContext(IMongoCollectionFactory mongoCollectionFactory, IMongoDatabase database)
    : MongoContextBase<DomainPersistenceSession>(mongoCollectionFactory, Collection), IPersistenceSessionsContext
{
    private const string Collection = "persistenceSessions";

    private bool _keyIndexReady;

    public async Task<bool> SaveIfNewer(DomainPersistenceSession session, string sessionId)
    {
        await EnsureUniqueKeyIndex();

        var key = session.Key;
        var enqueuedAt = session.SaveEnqueuedAt;
        Expression<Func<DomainPersistenceSession, bool>> filter = enqueuedAt is null
            ? x => x.Key == key && (x.SaveId == null || x.SaveId == "")
            : x => x.Key == key && (x.SaveEnqueuedAt == null || x.SaveEnqueuedAt < enqueuedAt);

        var update = Builders<DomainPersistenceSession>.Update.Set(x => x.Objects, session.Objects)
                                                       .Set(x => x.DeletedObjects, session.DeletedObjects)
                                                       .Set(x => x.Players, session.Players)
                                                       .Set(x => x.Markers, session.Markers)
                                                       .Set(x => x.ArmaDateTime, session.ArmaDateTime)
                                                       .Set(x => x.CustomData, session.CustomData)
                                                       .Set(x => x.SavedAt, session.SavedAt)
                                                       .Unset(x => x.SaveId)
                                                       .Unset(x => x.BodySha256);
        update = session.ServerPort == 0 ? update.Unset(x => x.ServerPort) : update.Set(x => x.ServerPort, session.ServerPort);
        update = string.IsNullOrEmpty(session.LegacyBodySha256)
            ? update.Unset(x => x.LegacyBodySha256)
            : update.Set(x => x.LegacyBodySha256, session.LegacyBodySha256);
        if (enqueuedAt is not null)
        {
            update = update.Set(x => x.SaveEnqueuedAt, enqueuedAt);
        }

        if (!string.IsNullOrEmpty(sessionId))
        {
            update = update.AddToSet(x => x.MissionSessionIds, sessionId);
        }

        try
        {
            await Upsert(filter, update);
            return true;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await FindAndUpdate(filter, update);
        }
    }

    public async Task<SaveCommitResult> CommitReceipt(DomainPersistenceSession session, string sessionId, string saveId, string sha256, int serverPort)
    {
        await EnsureUniqueKeyIndex();
        var collection = database.GetCollection<DomainPersistenceSession>(Collection)
                                 .WithWriteConcern(PersistenceReceiptCommit.JournaledMajority)
                                 .WithReadConcern(ReadConcern.Majority)
                                 .WithReadPreference(ReadPreference.Primary);
        return await PersistenceReceiptCommit.Commit(collection, session, sessionId, saveId, sha256, serverPort);
    }

    private async Task EnsureUniqueKeyIndex()
    {
        if (_keyIndexReady)
        {
            return;
        }

        var model = new CreateIndexModel<DomainPersistenceSession>(
            Builders<DomainPersistenceSession>.IndexKeys.Ascending(x => x.Key),
            new CreateIndexOptions { Name = "ix_key", Unique = true }
        );
        await database.GetCollection<DomainPersistenceSession>(Collection).Indexes.CreateOneAsync(model);
        _keyIndexReady = true;
    }
}
