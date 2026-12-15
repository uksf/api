using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public interface IResourceStore
{
    Task EnsureCollectionsAsync(CancellationToken cancellationToken);
    Task EnsureSummaryIndexAsync(CancellationToken cancellationToken);
    Task InsertSampleAsync(bool fast, ResourceSample sample, CancellationToken cancellationToken);
    Task SaveRunAsync(ResourceRun run, CancellationToken cancellationToken);
    Task SaveEventAsync(ResourceEvent resourceEvent, CancellationToken cancellationToken);
    Task<List<ResourceRun>> OpenOrRecentRunsAsync(DateTime now, CancellationToken cancellationToken);
    Task CloseOpenEventsAsync(CancellationToken cancellationToken);
    Task<List<ResourceRun>> RunsAsync(int limit);
    Task<List<ResourceEvent>> EventsAsync(DateTime from, DateTime to);
    Task<List<ResourceSample>> SamplesAsync(bool fast, DateTime from, DateTime to);
    Task<ResourceSample> NearestSampleAsync(DateTime at);
}

public class ResourceStore(IMongoDatabase database) : IResourceStore
{
    public const string FastCollection = "resourceSamplesFast";
    public const string SlowCollection = "resourceSamplesSlow";
    public static readonly TimeSpan FastRetention = TimeSpan.FromDays(14);
    public static readonly TimeSpan SlowRetention = TimeSpan.FromDays(30);
    public static readonly TimeSpan EventRetention = TimeSpan.FromDays(30);

    private IMongoCollection<StoredRun> Runs => database.GetCollection<StoredRun>("resourceRuns");
    private IMongoCollection<StoredEvent> Events => database.GetCollection<StoredEvent>("resourceEvents");
    private IMongoCollection<ResourceRunSummary> RunSummaries => database.GetCollection<ResourceRunSummary>(ResourceRunSummaryStore.Collection);
    private IMongoCollection<BsonDocument> Samples(bool fast) => database.GetCollection<BsonDocument>(fast ? FastCollection : SlowCollection);

    public async Task EnsureCollectionsAsync(CancellationToken cancellationToken)
    {
        var existing = await (await database.ListCollectionNamesAsync(cancellationToken: cancellationToken)).ToListAsync(cancellationToken);
        foreach (var (name, retention) in new[] { (FastCollection, FastRetention), (SlowCollection, SlowRetention) })
        {
            if (!existing.Contains(name))
            {
                await database.CreateCollectionAsync(
                    name,
                    new CreateCollectionOptions
                    {
                        TimeSeriesOptions = new TimeSeriesOptions("t", granularity: TimeSeriesGranularity.Seconds), ExpireAfter = retention
                    },
                    cancellationToken
                );
            }
        }

        await Runs.Indexes.CreateManyAsync(
            [
                new CreateIndexModel<StoredRun>(
                    Builders<StoredRun>.IndexKeys.Ascending(run => run.ExpireAt),
                    new CreateIndexOptions { ExpireAfter = TimeSpan.Zero }
                ),
                new CreateIndexModel<StoredRun>(Builders<StoredRun>.IndexKeys.Descending(run => run.Start))
            ],
            cancellationToken
        );
        await Events.Indexes.CreateManyAsync(
            [
                new CreateIndexModel<StoredEvent>(
                    Builders<StoredEvent>.IndexKeys.Ascending(item => item.ExpireAt),
                    new CreateIndexOptions { ExpireAfter = TimeSpan.Zero }
                ),
                new CreateIndexModel<StoredEvent>(Builders<StoredEvent>.IndexKeys.Ascending(item => item.Start))
            ],
            cancellationToken
        );
    }

    public Task EnsureSummaryIndexAsync(CancellationToken cancellationToken) =>
        RunSummaries.Indexes.CreateOneAsync(ResourceRunSummaryStore.ExpiryIndex, cancellationToken: cancellationToken);

    public Task InsertSampleAsync(bool fast, ResourceSample sample, CancellationToken cancellationToken) =>
        Samples(fast).InsertOneAsync(CompactSample.ToBson(sample), cancellationToken: cancellationToken);

    public Task SaveRunAsync(ResourceRun run, CancellationToken cancellationToken) =>
        Runs.ReplaceOneAsync(stored => stored.Id == run.Id, StoredRun.From(run), new ReplaceOptions { IsUpsert = true }, cancellationToken);

    public Task SaveEventAsync(ResourceEvent resourceEvent, CancellationToken cancellationToken) =>
        Events.ReplaceOneAsync(
            stored => stored.Id == resourceEvent.Id,
            StoredEvent.From(resourceEvent),
            new ReplaceOptions { IsUpsert = true },
            cancellationToken
        );

    public async Task<List<ResourceRun>> OpenOrRecentRunsAsync(DateTime now, CancellationToken cancellationToken)
    {
        var recent = now - RunTracker.Tail;
        var runs = await Runs.Find(run => run.End == null || run.End >= recent).ToListAsync(cancellationToken);
        return runs.Select(run => run.ToRun()).ToList();
    }

    public async Task CloseOpenEventsAsync(CancellationToken cancellationToken)
    {
        foreach (var open in await Events.Find(item => item.End == null).ToListAsync(cancellationToken))
        {
            open.End = open.LastSeen;
            await Events.ReplaceOneAsync(item => item.Id == open.Id, open, cancellationToken: cancellationToken);
        }
    }

    public async Task<List<ResourceRun>> RunsAsync(int limit)
    {
        var runs = await Runs.Find(FilterDefinition<StoredRun>.Empty).SortByDescending(run => run.Start).Limit(limit).ToListAsync();
        return runs.Select(run => run.ToRun()).ToList();
    }

    public async Task<List<ResourceEvent>> EventsAsync(DateTime from, DateTime to)
    {
        var events = await Events.Find(item => item.Start <= to && (item.End == null || item.End >= from)).SortBy(item => item.Start).ToListAsync();
        return events.Select(item => item.ToEvent()).ToList();
    }

    public async Task<List<ResourceSample>> SamplesAsync(bool fast, DateTime from, DateTime to)
    {
        var filter = Builders<BsonDocument>.Filter.Gte("t", from) & Builders<BsonDocument>.Filter.Lte("t", to);
        var documents = await Samples(fast)
                              .Find(filter)
                              .Project(Builders<BsonDocument>.Projection.Exclude("p"))
                              .Sort(Builders<BsonDocument>.Sort.Ascending("t"))
                              .ToListAsync();
        foreach (var document in documents)
        {
            document["p"] = new BsonArray();
        }

        return documents.Select(CompactSample.FromBson).ToList();
    }

    public async Task<ResourceSample> NearestSampleAsync(DateTime at)
    {
        ResourceSample best = null;
        foreach (var fast in new[] { true, false })
        {
            var before = await Samples(fast)
                               .Find(Builders<BsonDocument>.Filter.Lte("t", at))
                               .Sort(Builders<BsonDocument>.Sort.Descending("t"))
                               .Limit(1)
                               .FirstOrDefaultAsync();
            var after = await Samples(fast)
                              .Find(Builders<BsonDocument>.Filter.Gte("t", at))
                              .Sort(Builders<BsonDocument>.Sort.Ascending("t"))
                              .Limit(1)
                              .FirstOrDefaultAsync();
            foreach (var document in new[] { before, after }.Where(document => document is not null))
            {
                var sample = CompactSample.FromBson(document);
                if (best is null || (sample.At - at).Duration() < (best.At - at).Duration())
                {
                    best = sample;
                }
            }
        }

        return best;
    }

    public class StoredRun
    {
        [BsonId, BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; }

        public string Kind { get; set; }
        public string RunKey { get; set; }
        public string Label { get; set; }
        public DateTime Start { get; set; }
        public DateTime? End { get; set; }
        public List<string> Instances { get; set; } = [];
        public DateTime LastArma { get; set; }
        public DateTime LastSeen { get; set; }
        public DateTime ExpireAt { get; set; }

        public static StoredRun From(ResourceRun run) =>
            new()
            {
                Id = run.Id,
                Kind = run.Kind,
                RunKey = run.RunKey,
                Label = run.Label,
                Start = run.Start,
                End = run.End,
                Instances = [.. run.Instances],
                LastArma = run.LastArma,
                LastSeen = run.LastSeen,
                ExpireAt = run.ExpireAt
            };

        public ResourceRun ToRun() =>
            new()
            {
                Id = Id,
                Kind = Kind,
                RunKey = RunKey,
                Label = Label,
                Start = Start,
                End = End,
                Instances = [.. Instances],
                LastArma = LastArma,
                LastSeen = LastSeen,
                ExpireAt = ExpireAt
            };
    }

    public class StoredEvent
    {
        [BsonId, BsonRepresentation(BsonType.ObjectId)]
        public string Id { get; set; }

        public string Rule { get; set; }
        public string Target { get; set; }
        public string Label { get; set; }
        public string Level { get; set; }
        public DateTime Start { get; set; }
        public DateTime? End { get; set; }
        public int? Peak { get; set; }
        public string Detail { get; set; }
        public DateTime LastSeen { get; set; }
        public DateTime ExpireAt { get; set; }

        public static StoredEvent From(ResourceEvent item) =>
            new()
            {
                Id = item.Id,
                Rule = item.Rule,
                Target = item.Target,
                Label = item.Label,
                Level = item.Level,
                Start = item.Start,
                End = item.End,
                Peak = item.Peak,
                Detail = item.Detail,
                LastSeen = item.LastSeen,
                ExpireAt = item.LastSeen + EventRetention
            };

        public ResourceEvent ToEvent() =>
            new()
            {
                Id = Id,
                Rule = Rule,
                Target = Target,
                Label = Label,
                Level = Level,
                Start = Start,
                End = End,
                Peak = Peak,
                Detail = Detail,
                LastSeen = LastSeen
            };
    }
}
