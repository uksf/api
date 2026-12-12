using MongoDB.Driver;

namespace UKSF.Api.ArmaServer.Telemetry;

public sealed class TelemetryIndex(IMongoDatabase database) : ITelemetryIndex
{
    private readonly IMongoCollection<TelemetryEntry> _entries = database.GetCollection<TelemetryEntry>("telemetrySegments")
                                                                         .WithReadConcern(ReadConcern.Majority)
                                                                         .WithWriteConcern(WriteConcern.WMajority);

    private readonly IMongoCollection<TelemetryEntry> _local = database.GetCollection<TelemetryEntry>("telemetrySegments")
                                                                       .WithReadConcern(ReadConcern.Local)
                                                                       .WithReadPreference(ReadPreference.Primary);

    private readonly IMongoCollection<TelemetryToken> _tokens = database.GetCollection<TelemetryToken>("telemetryTokens");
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
                new CreateIndexModel<TelemetryEntry>(
                    Builders<TelemetryEntry>.IndexKeys.Ascending(x => x.RunId).Ascending(x => x.ProducerId).Ascending(x => x.SegNo),
                    new CreateIndexOptions { Name = "ix_run_producer_segment", Unique = true }
                )
            );
            await _tokens.Indexes.CreateOneAsync(
                new CreateIndexModel<TelemetryToken>(
                    Builders<TelemetryToken>.IndexKeys.Ascending(x => x.Hash),
                    new CreateIndexOptions { Name = "ix_token_hash", Unique = true }
                )
            );
            await _tokens.Indexes.CreateOneAsync(
                new CreateIndexModel<TelemetryToken>(
                    Builders<TelemetryToken>.IndexKeys.Ascending(x => x.ExpiresAt),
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

    public async Task<TelemetryEntry> Get(string runId, int producerId, int segNo)
    {
        await EnsureIndexes();
        return await _entries.Find(x => x.RunId == runId && x.ProducerId == producerId && x.SegNo == segNo).FirstOrDefaultAsync();
    }

    public async Task<TelemetryEntry> GetLocal(string runId, int producerId, int segNo)
    {
        await EnsureIndexes();
        return await _local.Find(x => x.RunId == runId && x.ProducerId == producerId && x.SegNo == segNo).FirstOrDefaultAsync();
    }

    public async Task<TelemetryInsertResult> Insert(TelemetryEntry entry)
    {
        await EnsureIndexes();
        try
        {
            await _entries.InsertOneAsync(entry);
            return new TelemetryInsertResult("inserted", entry);
        }
        catch (MongoWriteException exception) when (exception.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            var found = await Get(entry.RunId, entry.ProducerId, entry.SegNo);
            return found is null ? null : new TelemetryInsertResult("found", found);
        }
    }

    public async Task SaveToken(TelemetryToken token)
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
