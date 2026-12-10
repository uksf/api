using MongoDB.Driver;

namespace UKSF.Api.ArmaServer.Collector;

public sealed class CollectorIndex(IMongoDatabase database) : ICollectorIndex
{
    private readonly IMongoCollection<CollectorEntry> _entries = database.GetCollection<CollectorEntry>("collectorSegments");
    private readonly IMongoCollection<CollectorToken> _tokens = database.GetCollection<CollectorToken>("collectorTokens");
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private bool _ready;

    private async Task EnsureIndexes()
    {
        if (_ready) return;
        await _indexLock.WaitAsync();
        try
        {
            if (_ready) return;
            await _entries.Indexes.CreateOneAsync(
                new CreateIndexModel<CollectorEntry>(
                    Builders<CollectorEntry>.IndexKeys.Ascending(x => x.RunId).Ascending(x => x.ProducerId).Ascending(x => x.SegNo),
                    new CreateIndexOptions { Name = "ix_run_producer_segment", Unique = true }
                )
            );
            await _tokens.Indexes.CreateOneAsync(
                new CreateIndexModel<CollectorToken>(
                    Builders<CollectorToken>.IndexKeys.Ascending(x => x.Hash),
                    new CreateIndexOptions { Name = "ix_token_hash", Unique = true }
                )
            );
            await _tokens.Indexes.CreateOneAsync(
                new CreateIndexModel<CollectorToken>(
                    Builders<CollectorToken>.IndexKeys.Ascending(x => x.ExpiresAt),
                    new CreateIndexOptions { Name = "ix_token_expiry", ExpireAfter = TimeSpan.Zero }
                )
            );
            _ready = true;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    public async Task<CollectorEntry> Get(string runId, int producerId, int? segNo)
    {
        await EnsureIndexes();
        return await _entries.Find(x => x.RunId == runId && x.ProducerId == producerId && x.SegNo == segNo).FirstOrDefaultAsync();
    }

    public async Task<CollectorEntry> Insert(CollectorEntry entry)
    {
        await EnsureIndexes();
        try
        {
            await _entries.InsertOneAsync(entry);
            return entry;
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return await Get(entry.RunId, entry.ProducerId, entry.SegNo);
        }
    }

    public async Task SaveToken(CollectorToken token)
    {
        await EnsureIndexes();
        await _tokens.InsertOneAsync(token);
    }

    public async Task<bool> ValidToken(string hash, string runId, int producerId, DateTime now)
    {
        await EnsureIndexes();
        return await _tokens.Find(x => x.Hash == hash && x.RunId == runId && x.ProducerId == producerId && x.ExpiresAt > now).AnyAsync();
    }
}
