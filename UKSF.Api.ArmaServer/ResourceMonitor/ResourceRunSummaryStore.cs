using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.ResourceMonitor;

public interface IResourceRunSummaryStore
{
    Task<List<ResourceRunSummary>> SummariesAsync(List<ResourceRun> runs);
    Task SummariseSettledRunsAsync(CancellationToken cancellationToken);
}

public class ResourceRunSummaryStore(IMongoDatabase database, IResourceStore store, IClock clock, int sampleCap = ResourceRunSummaryStore.DefaultSampleCap)
    : IResourceRunSummaryStore
{
    public const string Collection = "resourceRunSummaries";
    public const int DefaultSampleCap = 10000;
    public const int RunsPerPass = 20;
    public const int RunsConsidered = 500;
    public static readonly TimeSpan Settle = RunTracker.Tail + TimeSpan.FromMinutes(2);

    private IMongoCollection<ResourceRunSummary> Summaries => database.GetCollection<ResourceRunSummary>(Collection);

    public static CreateIndexModel<ResourceRunSummary> ExpiryIndex =>
        new(Builders<ResourceRunSummary>.IndexKeys.Ascending(summary => summary.ExpireAt), new CreateIndexOptions { ExpireAfter = TimeSpan.Zero });

    public async Task<List<ResourceRunSummary>> SummariesAsync(List<ResourceRun> runs)
    {
        var stored = await StoredAsync(runs);
        return runs.Select(run => stored.GetValueOrDefault(run.Id) ?? ResourceRunSummary.PendingFor(run)).ToList();
    }

    public async Task SummariseSettledRunsAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow();
        var settled = (await store.RunsAsync(RunsConsidered)).Where(run => run.End is { } end && end <= now - Settle).ToList();
        var stored = await StoredAsync(settled);
        foreach (var run in settled.Where(run => NeedsSummary(run, stored.GetValueOrDefault(run.Id), now)).Take(RunsPerPass))
        {
            var samples = await SamplesAsync(run, cancellationToken);
            var summary = ResourceRunSummary.Summarise(run, samples, await store.EventsAsync(run.Start, run.End.Value));
            summary.Partial = samples.Count >= sampleCap || run.Start < now - ResourceStore.SlowRetention;
            await Summaries.ReplaceOneAsync(existing => existing.RunId == run.Id, summary, new ReplaceOptions { IsUpsert = true }, cancellationToken);
        }
    }

    private static bool NeedsSummary(ResourceRun run, ResourceRunSummary stored, DateTime now) =>
        stored is null || (stored.RedAlerts is null && run.Start >= now - ResourceStore.SlowRetention);

    private async Task<Dictionary<string, ResourceRunSummary>> StoredAsync(List<ResourceRun> runs)
    {
        var runIds = runs.Select(run => run.Id).ToList();
        return (await Summaries.Find(summary => runIds.Contains(summary.RunId)).ToListAsync()).ToDictionary(summary => summary.RunId);
    }

    private async Task<List<ResourceSample>> SamplesAsync(ResourceRun run, CancellationToken cancellationToken)
    {
        var filter = Builders<BsonDocument>.Filter.Gte("t", run.Start) & Builders<BsonDocument>.Filter.Lte("t", run.End.Value);
        var documents = await database.GetCollection<BsonDocument>(ResourceStore.SlowCollection)
                                      .Find(filter)
                                      .Project(Builders<BsonDocument>.Projection.Exclude("p"))
                                      .Sort(Builders<BsonDocument>.Sort.Ascending("t").Ascending("_id"))
                                      .Limit(sampleCap)
                                      .ToListAsync(cancellationToken);
        foreach (var document in documents)
        {
            document["p"] = new BsonArray();
        }

        return documents.Select(CompactSample.FromBson).ToList();
    }
}
