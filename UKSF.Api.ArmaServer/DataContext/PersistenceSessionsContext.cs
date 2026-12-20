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

    private bool _indexesReady;

    public async Task<bool> SaveIfNewer(DomainPersistenceSession session, string sessionId)
    {
        await EnsureIndexes();

        var key = session.Key;
        var enqueuedAt = session.SaveEnqueuedAt;
        FilterDefinition<DomainPersistenceSession> write = enqueuedAt is null
            ? Builders<DomainPersistenceSession>.Filter.Where(x => x.Key == key)
            : Builders<DomainPersistenceSession>.Filter.Where(x => x.Key == key && (x.SaveEnqueuedAt == null || x.SaveEnqueuedAt < enqueuedAt));
        var collection = database.GetCollection<DomainPersistenceSession>(Collection);
        var existing = await collection.Find(x => x.Key == key).FirstOrDefaultAsync();
        var stoppedPort = await PersistenceSlotGuard.StoppedPort(database, existing, session.ServerPort);
        var filter = PersistenceSlotGuard.Allowing(write, session.ServerPort, stoppedPort);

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
            await collection.UpdateOneAsync(filter, update, new UpdateOptions { IsUpsert = true });
            return true;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var replaced = await collection.FindOneAndUpdateAsync(filter, update);
            if (replaced is not null)
            {
                return true;
            }

            var stored = await collection.Find(x => x.Key == key).FirstOrDefaultAsync();
            stoppedPort = await PersistenceSlotGuard.StoppedPort(database, stored, session.ServerPort);
            PersistenceSlotGuard.RefuseIfForeign(stored, key, session.ServerPort, stoppedPort);
            if (stored?.SaveEnqueuedAt == enqueuedAt &&
                enqueuedAt is not null &&
                !string.IsNullOrEmpty(stored.LegacyBodySha256) &&
                stored.LegacyBodySha256 != session.LegacyBodySha256)
            {
                throw new UKSF.Api.ArmaServer.Services.PersistenceSaveRejectedException($"persistence_save for key '{key}' has conflicting content");
            }

            return false;
        }
    }

    public async Task<SaveCommitResult> CommitReceipt(DomainPersistenceSession session, string sessionId, string saveId, string sha256, int serverPort)
    {
        using var deadline = new CancellationTokenSource(PersistenceReceiptCommit.AcknowledgementBudget);
        await EnsureIndexes(deadline.Token);
        var collection = database.GetCollection<DomainPersistenceSession>(Collection)
                                 .WithWriteConcern(PersistenceReceiptCommit.JournaledMajority)
                                 .WithReadConcern(ReadConcern.Majority)
                                 .WithReadPreference(ReadPreference.Primary);
        return await PersistenceReceiptCommit.Commit(database, collection, session, sessionId, saveId, sha256, serverPort, deadline.Token);
    }

    private async Task EnsureIndexes(CancellationToken cancellationToken = default)
    {
        if (_indexesReady)
        {
            return;
        }

        var collection = database.GetCollection<DomainPersistenceSession>(Collection);
        await collection.Indexes.CreateOneAsync(
            new CreateIndexModel<DomainPersistenceSession>(
                Builders<DomainPersistenceSession>.IndexKeys.Ascending(x => x.Key),
                new CreateIndexOptions { Name = "ix_key", Unique = true }
            ),
            cancellationToken: cancellationToken
        );
        await collection.Indexes.CreateOneAsync(
            new CreateIndexModel<DomainPersistenceSession>(
                Builders<DomainPersistenceSession>.IndexKeys.Ascending(x => x.ServerPort).Descending(x => x.SavedAt),
                new CreateIndexOptions { Name = "ix_server_port_saved_at" }
            ),
            cancellationToken: cancellationToken
        );
        _indexesReady = true;
    }
}
