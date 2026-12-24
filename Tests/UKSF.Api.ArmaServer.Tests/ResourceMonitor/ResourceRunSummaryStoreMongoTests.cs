using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.ResourceMonitor;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.ResourceMonitor.ResourceRunSummaryTests;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public sealed class ResourceRunSummaryStoreMongoTests : IDisposable
{
    private static readonly DateTime End = T0.AddMinutes(1);
    private readonly SummaryMongo _mongo = new() { Now = T0.AddDays(1) };

    public void Dispose() => _mongo.Dispose();

    [Fact]
    public async Task RunSummary_Run_Ended_One_Minute_Ago_Is_Pending()
    {
        await SeedRun();
        _mongo.Now = End.AddMinutes(1);
        var summaries = _mongo.Summaries();

        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var summary = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single();

        summary.Pending.Should().BeTrue();
        summary.RunEnd.Should().Be(End);
        summary.Samples.Should().Be(0);
        summary.PeakPlayers.Should().BeNull();
        summary.AvgHostCpuPercent.Should().BeNull();
    }

    [Fact]
    public async Task RunSummary_Settled_Run_Is_Stored_Once_And_Never_Changes()
    {
        await SeedRun();
        _mongo.Now = End + ResourceRunSummaryStore.Settle;
        var summaries = _mongo.Summaries();

        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var first = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single();
        await _mongo.Insert(Sample(T0.AddSeconds(45), 400, 9000, Server(60, 900, 9000)));
        _mongo.Now = T0.AddDays(1);
        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var second = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single();

        first.Pending.Should().BeFalse();
        first.Partial.Should().BeFalse();
        first.Samples.Should().Be(2);
        first.PeakPlayers.Should().Be(20);
        first.AvgHostCpuPercent.Should().Be(50);
        first.AvgHostMemoryMiB.Should().Be(3000);
        second.Should().BeEquivalentTo(first);
    }

    [Fact]
    public async Task RunSummary_Counts_Every_Sample_At_The_Run_Boundaries_Including_Equal_Timestamps()
    {
        await _mongo.Prepare();
        await _mongo.Save(OpRun(T0, End));
        foreach (var at in new[] { T0.AddSeconds(-1), T0, T0, End, End, End.AddSeconds(1) })
        {
            await _mongo.Insert(Sample(at, 100, 2000, Server(12, 100, 1000)));
        }

        var summaries = _mongo.Summaries();
        await summaries.SummariseSettledRunsAsync(CancellationToken.None);

        (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single().Samples.Should().Be(4);
    }

    [Fact]
    public async Task RunSummary_Cut_By_The_Sample_Cap_Is_Partial()
    {
        await SeedRun();
        await _mongo.Insert(Sample(T0.AddSeconds(45), 400, 9000, Server(60, 900, 9000)));
        var summaries = _mongo.Summaries(sampleCap: 2);

        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var summary = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single();

        summary.Partial.Should().BeTrue();
        summary.Samples.Should().Be(2);
        summary.PeakPlayers.Should().Be(20);
    }

    [Fact]
    public async Task RunSummary_Started_Before_Sample_Retention_Is_Partial()
    {
        await SeedRun();
        _mongo.Now = T0 + ResourceStore.SlowRetention + TimeSpan.FromMinutes(1);
        var summaries = _mongo.Summaries();

        await summaries.SummariseSettledRunsAsync(CancellationToken.None);

        (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single().Partial.Should().BeTrue();
    }

    [Fact]
    public async Task RunSummary_Backfill_Is_Bounded_Per_Pass()
    {
        await _mongo.Prepare();
        for (var i = 0; i <= ResourceRunSummaryStore.RunsPerPass; i++)
        {
            await _mongo.Save(OpRun(T0.AddHours(i), T0.AddHours(i).AddMinutes(30)));
        }

        var summaries = _mongo.Summaries();

        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var afterOne = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(100))).Count(summary => !summary.Pending);
        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var afterTwo = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(100))).Count(summary => !summary.Pending);

        afterOne.Should().Be(ResourceRunSummaryStore.RunsPerPass);
        afterTwo.Should().Be(ResourceRunSummaryStore.RunsPerPass + 1);
    }

    [Fact]
    public async Task RunSummary_Counts_The_Red_And_Amber_Alerts_That_Were_Active_During_The_Run()
    {
        await SeedRun();
        await SaveAlert(AlertLevels.Red, T0.AddMinutes(-5), T0.AddSeconds(10));
        await SaveAlert(AlertLevels.Amber, T0.AddSeconds(20), T0.AddSeconds(30));
        await SaveAlert(AlertLevels.Amber, T0.AddSeconds(50), null);
        await SaveAlert(AlertLevels.Red, T0.AddMinutes(-5), T0.AddMinutes(-1));
        await SaveAlert(AlertLevels.Red, End.AddSeconds(1), null);
        var summaries = _mongo.Summaries();

        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var summary = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single();

        summary.RedAlerts.Should().Be(1);
        summary.AmberAlerts.Should().Be(2);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(31, null)]
    public async Task RunSummary_Stored_Without_Alert_Counts_Is_Recalculated_Only_While_Its_Samples_Exist(int daysLater, int? expectedRed)
    {
        await SeedRun();
        await SaveAlert(AlertLevels.Red, T0, T0.AddSeconds(10));
        var summaries = _mongo.Summaries();
        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        await _mongo.Database.GetCollection<BsonDocument>(ResourceRunSummaryStore.Collection)
                    .UpdateManyAsync(
                        FilterDefinition<BsonDocument>.Empty,
                        new BsonDocument(
                            "$unset",
                            new BsonDocument
                            {
                                { "redAlerts", "" },
                                { "amberAlerts", "" },
                                { "RedAlerts", "" },
                                { "AmberAlerts", "" }
                            }
                        )
                    );
        (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single().RedAlerts.Should().BeNull();
        _mongo.Now = T0.AddDays(daysLater);

        await summaries.SummariseSettledRunsAsync(CancellationToken.None);
        var summary = (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Single();

        summary.RedAlerts.Should().Be(expectedRed);
        summary.Samples.Should().Be(2);
    }

    [Fact]
    public async Task RunSummary_Lists_Runs_Newest_First_Up_To_The_Limit()
    {
        await _mongo.Prepare();
        var older = OpRun(T0, T0.AddMinutes(1));
        var newer = OpRun(T0.AddHours(1), T0.AddHours(2));
        await _mongo.Save(older);
        await _mongo.Save(newer);
        var summaries = _mongo.Summaries();

        (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(10))).Select(summary => summary.RunId).Should().Equal(newer.Id, older.Id);
        (await summaries.SummariesAsync(await _mongo.Store.RunsAsync(1))).Select(summary => summary.RunId).Should().Equal(newer.Id);
    }

    private Task SaveAlert(string level, DateTime start, DateTime? end) =>
        _mongo.Store.SaveEventAsync(
            new ResourceEvent
            {
                Id = ObjectId.GenerateNewId().ToString(),
                Rule = Rules.HostCpu,
                Target = "host",
                Label = "Host CPU",
                Level = level,
                Start = start,
                End = end,
                LastSeen = DateTime.UtcNow
            },
            CancellationToken.None
        );

    private async Task SeedRun()
    {
        await _mongo.Prepare();
        await _mongo.Save(OpRun(T0, End));
        await _mongo.Insert(Sample(T0, 100, 2000, Server(12, 100, 1000)));
        await _mongo.Insert(Sample(T0.AddSeconds(30), 300, 4000, Server(20, 300, 3000)));
    }
}
