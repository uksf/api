using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetryDistanceArchiveTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-distance-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly TelemetryStatisticsPass _pass;
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetryDistanceArchiveTests()
    {
        Directory.CreateDirectory(_archive);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"distance-{ObjectId.GenerateNewId()}");
        _pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => _archive, Moq.Mock.Of<IUksfLogger>());
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
    }

    [Fact]
    public async Task Archive_handoff_is_thirty_metres_and_the_run_keeps_non_pose_rows_only()
    {
        var server = new SegmentWriter(producer: 1).At(0)
                                                   .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                                   .At(2, 500)
                                                   .Row(12, "2:1")
                                                   .At(3)
                                                   .Pose("2:1", 20, 0, 0)
                                                   .At(4)
                                                   .Pose("2:1", 30, 0, 0)
                                                   .At(5)
                                                   .Row(20);
        var headless = new SegmentWriter(producer: 2).At(1).Pose("2:1", 0, 0, 0).At(2).Pose("2:1", 10, 0, 0);
        await Store("run", 1, server);
        await Store("run", 2, headless);

        (await _pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("run");
        var stats = await _database.GetCollection<UKSF.Api.ArmaServer.Models.PlayerMissionStats>("playerMissionStats")
                                   .Find(x => x.MissionSessionId == "run" && x.PlayerUid == "P1")
                                   .SingleAsync();
        stats.DistanceOnFoot.Should().Be(30);

        var retained = new TelemetryRun(Read("run"));
        retained.Rows.Should().NotBeEmpty();
        retained.Rows.Should().NotContain(x => x.Kind == 0);
    }

    private IEnumerable<TelemetryRow> Read(string run)
    {
        var segments = _database.GetCollection<TelemetryEntry>("telemetrySegments").Find(x => x.RunId == run).ToList();
        foreach (var segment in segments.OrderBy(x => x.ProducerId).ThenBy(x => x.SegNo))
        {
            using var stream = File.OpenRead(Path.Combine(_archive, segment.Sha256));
            foreach (var row in TelemetryRows.Read(stream)) yield return row;
        }
    }

    private async Task Store(string run, int producer, SegmentWriter writer)
    {
        var bytes = writer.Sealed();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = run,
                ProducerId = producer,
                SegNo = 1,
                Sha256 = hash,
                ReceivedAt = Received
            }
        );
    }
}
