using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetryLegacyMarkerTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-legacy-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly TelemetryStatisticsPass _pass;
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetryLegacyMarkerTests()
    {
        Directory.CreateDirectory(_archive);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"legacy-{ObjectId.GenerateNewId()}");
        _pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database, _logger.Object), () => _archive);
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
    }

    [Fact]
    public async Task Genuine_row_in_each_bucket_refuses_and_a_mixed_lifecycle_bucket_refuses()
    {
        await Store("combat-run");
        await Players("combat-run", 9);
        await _database.GetCollection<MissionStatsEventsCombat>("missionStatsEventsCombat")
                       .InsertOneAsync(new MissionStatsEventsCombat { MissionSessionId = "combat-run", Events = [new BsonDocument("type", "kill")] });
        await Store("sampler-run");
        await Players("sampler-run", 8);
        await _database.GetCollection<MissionStatsEventsSampler>("missionStatsEventsSampler")
                       .InsertOneAsync(
                           new MissionStatsEventsSampler
                           {
                               MissionSessionId = "sampler-run",
                               PlayerUid = "P1",
                               DistanceOnFoot = [3]
                           }
                       );
        await Store("lifecycle-run");
        await Players("lifecycle-run", 7);
        await Lifecycle("lifecycle-run", new BsonDocument { { "type", "player_connected" }, { "uid", "P1" } });
        await Store("mixed-run");
        await Players("mixed-run", 6);
        await Lifecycle(
            "mixed-run",
            new BsonDocument { { "type", "mission_ended" }, { "synthetic", true } },
            new BsonDocument { { "type", "player_connected" }, { "uid", "P1" } }
        );

        (await _pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().BeEmpty();

        (await Shots("combat-run")).Should().Be(9);
        (await Shots("sampler-run")).Should().Be(8);
        (await Shots("lifecycle-run")).Should().Be(7);
        (await Shots("mixed-run")).Should().Be(6);
    }

    [Fact]
    public async Task Synthetic_only_session_builds_and_rebuilds_after_a_late_segment()
    {
        await Store("killed-run");
        await Lifecycle(
            "killed-run",
            new BsonDocument
            {
                { "type", "mission_ended" },
                { "sessionId", "killed-run" },
                { "synthetic", true }
            },
            new BsonDocument
            {
                { "type", "player_disconnected" },
                { "uid", "P1" },
                { "synthetic", true }
            }
        );

        (await _pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("killed-run");
        (await Shots("killed-run")).Should().Be(1);

        await Store("killed-run", 2, Late());
        (await _pass.Run(Received.AddMinutes(13), CancellationToken.None)).Should().Equal("killed-run");
        (await Shots("killed-run")).Should().Be(2);
        _logger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("Refusing telemetry statistics"))), Times.Never);
    }

    [Fact]
    public async Task Refusal_warning_is_logged_once_across_a_retry_and_a_late_segment()
    {
        await Store("legacy-run");
        await Players("legacy-run", 9);
        await _database.GetCollection<MissionStatsEventsCombat>("missionStatsEventsCombat")
                       .InsertOneAsync(new MissionStatsEventsCombat { MissionSessionId = "legacy-run", Events = [new BsonDocument("type", "kill")] });

        (await _pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().BeEmpty();
        (await _pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().BeEmpty();
        await Store("legacy-run", 2, Late(), Received.AddMinutes(10));
        (await _pass.Run(Received.AddMinutes(13), CancellationToken.None)).Should().BeEmpty();

        (await Shots("legacy-run")).Should().Be(9);
        _logger.Verify(
            x => x.LogWarning("Refusing telemetry statistics for run legacy-run: the legacy path already wrote statistics for this session"),
            Times.Once
        );
    }

    private IMongoCollection<PlayerMissionStats> PlayerStats => _database.GetCollection<PlayerMissionStats>("playerMissionStats");

    private async Task<int> Shots(string run) => (await PlayerStats.Find(x => x.MissionSessionId == run && x.PlayerUid == "P1").SingleAsync()).TotalShots;

    private Task Players(string run, int shots) =>
        PlayerStats.InsertOneAsync(
            new PlayerMissionStats
            {
                MissionSessionId = run,
                PlayerUid = "P1",
                TotalShots = shots
            }
        );

    private Task Lifecycle(string run, params BsonDocument[] events) =>
        _database.GetCollection<MissionStatsEventsLifecycle>("missionStatsEventsLifecycle")
                 .InsertOneAsync(new MissionStatsEventsLifecycle { MissionSessionId = run, Events = [..events] });

    private Task Store(string run, int producer = 1, SegmentWriter writer = null, DateTime? received = null) =>
        Save(run, producer, (writer ?? Server()).Sealed(), received ?? Received);

    private async Task Save(string run, int producer, byte[] bytes, DateTime received)
    {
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
                ReceivedAt = received
            }
        );
    }

    private static SegmentWriter Server() =>
        TelemetryKillTests.Base()
                          .At(1)
                          .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0])
                          .Hit(1, "3:1", [30, 40, 0], "head")
                          .Row(4, "3:1", "2:1", "2:1")
                          .At(2)
                          .Row(20);

    private static SegmentWriter Late() =>
        new SegmentWriter(producer: 2).At(1).Row(7, "2:1", 1).Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0]);
}
