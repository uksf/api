using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public sealed class ResourceStoreMongoTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly IMongoDatabase _database;
    private readonly ResourceStore _store;

    public ResourceStoreMongoTests()
    {
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"resources-{ObjectId.GenerateNewId()}");
        _store = new ResourceStore(_database);
    }

    public void Dispose() => _runner.Dispose();

    [Fact]
    public async Task Sample_collections_are_time_series_with_their_retention_and_creation_is_repeatable()
    {
        await _store.EnsureCollectionsAsync(CancellationToken.None);
        await _store.EnsureCollectionsAsync(CancellationToken.None);

        var collections = await (await _database.ListCollectionsAsync()).ToListAsync();
        var fast = collections.Single(collection => collection["name"] == ResourceStore.FastCollection);
        fast["type"].AsString.Should().Be("timeseries");
        fast["options"]["expireAfterSeconds"].ToInt64().Should().Be((long)ResourceStore.FastRetention.TotalSeconds);
        collections.Single(collection => collection["name"] == ResourceStore.SlowCollection)["options"]["expireAfterSeconds"]
                   .ToInt64()
                   .Should()
                   .Be((long)ResourceStore.SlowRetention.TotalSeconds);
    }

    [Fact]
    public async Task History_reads_samples_without_processes_and_the_nearest_sample_keeps_them()
    {
        await _store.EnsureCollectionsAsync(CancellationToken.None);
        await _store.InsertSampleAsync(true, CompactSampleTests.Full(T0), CancellationToken.None);
        await _store.InsertSampleAsync(true, CompactSampleTests.Full(T0.AddSeconds(2)), CancellationToken.None);
        await _store.InsertSampleAsync(false, CompactSampleTests.Full(T0.AddSeconds(30), 30), CancellationToken.None);

        var fast = await _store.SamplesAsync(true, T0, T0.AddMinutes(1));
        var nearest = await _store.NearestSampleAsync(T0.AddSeconds(25));

        fast.Select(sample => sample.At).Should().Equal(T0, T0.AddSeconds(2));
        fast.Should().OnlyContain(sample => sample.Processes.Count == 0 && sample.Arma.Single().MainThread == 95);
        nearest.At.Should().Be(T0.AddSeconds(30));
        nearest.Interval.Should().Be(30);
        nearest.Processes.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Runs_and_events_upsert_and_startup_closes_events_left_open()
    {
        await _store.EnsureCollectionsAsync(CancellationToken.None);
        var run = new ResourceRun
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Kind = RunKinds.Op,
            RunKey = ArmaClassifier.OpRunKey,
            Label = "Op",
            Start = T0,
            LastArma = T0,
            LastSeen = T0,
            ExpireAt = T0.AddDays(14)
        };
        await _store.SaveRunAsync(run, CancellationToken.None);
        run.Instances.Add("Main");
        await _store.SaveRunAsync(run, CancellationToken.None);
        var open = new ResourceEvent
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Rule = Rules.HostCpu,
            Target = "host",
            Label = "Host",
            Level = AlertLevels.Amber,
            Start = T0,
            LastSeen = T0.AddMinutes(5)
        };
        await _store.SaveEventAsync(open, CancellationToken.None);

        await _store.CloseOpenEventsAsync(CancellationToken.None);

        (await _store.RunsAsync(10)).Single().Instances.Should().Equal("Main");
        (await _store.OpenOrRecentRunsAsync(T0.AddHours(1), CancellationToken.None)).Should().ContainSingle();
        var events = await _store.EventsAsync(T0.AddMinutes(1), T0.AddMinutes(2));
        events.Single().End.Should().Be(T0.AddMinutes(5));
        (await _store.EventsAsync(T0.AddMinutes(6), T0.AddMinutes(7))).Should().BeEmpty();
    }
}
