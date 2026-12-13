using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models.Persistence;

namespace UKSF.Api.ArmaServer.DataContext;

internal sealed class SaveNotDurableException : Exception;

internal static class PersistenceReceiptCommit
{
    internal static readonly TimeSpan AcknowledgementBudget = TimeSpan.FromSeconds(10);
    internal static readonly WriteConcern JournaledMajority = WriteConcern.WMajority.With(journal: true, wTimeout: AcknowledgementBudget);

    public static async Task<SaveCommitResult> Commit(
        IMongoDatabase database,
        IMongoCollection<DomainPersistenceSession> collection,
        DomainPersistenceSession session,
        string sessionId,
        string saveId,
        string sha256,
        int serverPort,
        CancellationToken cancellationToken
    )
    {
        session.SaveId = saveId;
        session.BodySha256 = sha256;
        session.ServerPort = serverPort;
        if (!string.IsNullOrEmpty(sessionId))
        {
            session.MissionSessionIds = [sessionId];
        }

        try
        {
            await collection.InsertOneAsync(session, cancellationToken: cancellationToken);
            return SaveCommitResult.Of(SaveCommitStatus.Committed, saveId, sha256);
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await ResolveExisting(database, collection, session, sessionId, saveId, sha256, serverPort, cancellationToken);
        }
    }

    private static async Task<SaveCommitResult> ResolveExisting(
        IMongoDatabase database,
        IMongoCollection<DomainPersistenceSession> collection,
        DomainPersistenceSession session,
        string sessionId,
        string saveId,
        string sha256,
        int serverPort,
        CancellationToken cancellationToken
    )
    {
        var stored = await Read(collection, session.Key, cancellationToken);
        var stoppedPort = await PersistenceSlotGuard.StoppedPort(database, stored, serverPort, cancellationToken);
        PersistenceSlotGuard.RefuseIfForeign(stored, session.Key, serverPort, stoppedPort);
        var classified = Classify(stored, saveId, sha256);
        if (classified is not null)
        {
            return classified;
        }

        var enqueuedAt = session.SaveEnqueuedAt;
        var write = Builders<DomainPersistenceSession>.Filter.Where(x => x.Key == session.Key &&
                                                                         x.SaveId != saveId &&
                                                                         (x.SaveEnqueuedAt == null || x.SaveEnqueuedAt < enqueuedAt)
        );
        var filter = PersistenceSlotGuard.Allowing(write, serverPort, stoppedPort);
        var update = Builders<DomainPersistenceSession>.Update.Set(x => x.Objects, session.Objects)
                                                       .Set(x => x.DeletedObjects, session.DeletedObjects)
                                                       .Set(x => x.Players, session.Players)
                                                       .Set(x => x.Markers, session.Markers)
                                                       .Set(x => x.ArmaDateTime, session.ArmaDateTime)
                                                       .Set(x => x.CustomData, session.CustomData)
                                                       .Set(x => x.SavedAt, session.SavedAt)
                                                       .Set(x => x.SaveEnqueuedAt, enqueuedAt)
                                                       .Set(x => x.SaveId, saveId)
                                                       .Set(x => x.BodySha256, sha256)
                                                       .Set(x => x.ServerPort, serverPort)
                                                       .Unset(x => x.LegacyBodySha256);
        if (!string.IsNullOrEmpty(sessionId))
        {
            update = update.AddToSet(x => x.MissionSessionIds, sessionId);
        }

        var replaced = await collection.FindOneAndUpdateAsync(
            filter,
            update,
            new FindOneAndUpdateOptions<DomainPersistenceSession> { ReturnDocument = ReturnDocument.After },
            cancellationToken
        );
        if (replaced is not null)
        {
            return SaveCommitResult.Of(SaveCommitStatus.Committed, saveId, sha256);
        }

        var current = await Read(collection, session.Key, cancellationToken);
        stoppedPort = await PersistenceSlotGuard.StoppedPort(database, current, serverPort, cancellationToken);
        PersistenceSlotGuard.RefuseIfForeign(current, session.Key, serverPort, stoppedPort);
        return Classify(current, saveId, sha256) ??
               SaveCommitResult.Of(current.SaveEnqueuedAt == session.SaveEnqueuedAt ? SaveCommitStatus.Conflict : SaveCommitStatus.Superseded, saveId, sha256);
    }

    private static async Task<DomainPersistenceSession> Read(
        IMongoCollection<DomainPersistenceSession> collection,
        string key,
        CancellationToken cancellationToken
    )
    {
        var stored = await collection.Find(x => x.Key == key).FirstOrDefaultAsync(cancellationToken);
        if (stored is null)
        {
            throw new SaveNotDurableException();
        }

        return stored;
    }

    private static SaveCommitResult Classify(DomainPersistenceSession stored, string saveId, string sha256)
    {
        if (stored.SaveId != saveId)
        {
            return null;
        }

        return stored.BodySha256 == sha256
            ? SaveCommitResult.Of(SaveCommitStatus.Duplicate, saveId, sha256)
            : SaveCommitResult.Of(SaveCommitStatus.Conflict, saveId, sha256);
    }
}
