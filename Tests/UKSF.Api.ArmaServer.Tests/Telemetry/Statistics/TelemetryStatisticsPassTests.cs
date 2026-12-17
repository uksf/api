using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetryStatisticsPassTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-statistics-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly TelemetryStatisticsPass _pass;
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetryStatisticsPassTests()
    {
        Directory.CreateDirectory(_archive);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"statistics-{ObjectId.GenerateNewId()}");
        _pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => _archive);
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
    }

    private IMongoCollection<PlayerMissionStats> Players => _database.GetCollection<PlayerMissionStats>("playerMissionStats");

    private async Task Store(string run, int producer, SegmentWriter writer, DateTime received)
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
                ReceivedAt = received
            }
        );
    }

    private static SegmentWriter ServerSegment(string run = "run") =>
        TelemetryKillTests.Base()
                          .At(1)
                          .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0])
                          .Hit(1, "3:1", [30, 40, 0], "head")
                          .Row(4, "3:1", "2:1", "2:1")
                          .At(2)
                          .Row(20);

    private static SegmentWriter LateClientSegment() =>
        new SegmentWriter(producer: 2).At(1).Row(7, "2:1", 1).Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0]);

    [Fact]
    public async Task Run_is_built_after_the_quiet_window_and_rebuilt_once_when_a_late_segment_arrives()
    {
        await Store("run", 1, ServerSegment(), Received);
        await Players.InsertOneAsync(
            new PlayerMissionStats
            {
                MissionSessionId = "run",
                PlayerUid = "P1",
                FpsMin = 40
            }
        );

        (await _pass.Run(Received.AddMinutes(1), CancellationToken.None)).Should().BeEmpty();
        (await _pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("run");
        var first = await Players.Find(x => x.MissionSessionId == "run" && x.PlayerUid == "P1").SingleAsync();
        first.Kills.Direct.Should().Be(1);
        first.TotalShots.Should().Be(1);
        first.TimesUnconscious.Should().Be(0);
        first.FpsMin.Should().Be(40);

        await Store("run", 2, LateClientSegment(), Received.AddMinutes(10));
        (await _pass.Run(Received.AddMinutes(13), CancellationToken.None)).Should().Equal("run");
        (await _pass.Run(Received.AddMinutes(14), CancellationToken.None)).Should().BeEmpty();

        var rebuilt = await Players.Find(x => x.MissionSessionId == "run").ToListAsync();
        rebuilt.Should().ContainSingle();
        rebuilt[0].Kills.Direct.Should().Be(1);
        rebuilt[0].TotalShots.Should().Be(2);
        rebuilt[0].TimesUnconscious.Should().Be(1);
        rebuilt[0].FpsMin.Should().Be(40);
        var mission = await _database.GetCollection<MissionStats>("missionStats").Find(x => x.MissionSessionId == "run").SingleAsync();
        mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1 });
        mission.Gaps.Should().BeEmpty();
    }

    [Fact]
    public async Task Pass_leaves_legacy_statistics_unchanged_and_still_writes_a_telemetry_only_session()
    {
        var logger = new Mock<IUksfLogger>();
        var pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database, logger.Object), () => _archive);
        await Store("legacy-run", 1, ServerSegment(), Received);
        await Players.InsertOneAsync(
            new PlayerMissionStats
            {
                MissionSessionId = "legacy-run",
                PlayerUid = "P1",
                TotalShots = 9,
                Kills = new KillStats { Direct = 4 }
            }
        );
        await _database.GetCollection<MissionStats>("missionStats").InsertOneAsync(new MissionStats { MissionSessionId = "legacy-run", VehiclesDestroyed = 3 });
        await _database.GetCollection<MissionStatsEventsCombat>("missionStatsEventsCombat")
                       .InsertOneAsync(new MissionStatsEventsCombat { MissionSessionId = "legacy-run", Events = [new BsonDocument("type", "kill")] });
        await Store("telemetry-run", 1, ServerSegment(), Received);

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("telemetry-run");

        var legacy = await Players.Find(x => x.MissionSessionId == "legacy-run" && x.PlayerUid == "P1").SingleAsync();
        legacy.TotalShots.Should().Be(9);
        legacy.Kills.Direct.Should().Be(4);
        (await _database.GetCollection<MissionStats>("missionStats").Find(x => x.MissionSessionId == "legacy-run").SingleAsync()).VehiclesDestroyed.Should()
            .Be(3);
        logger.Verify(
            x => x.LogWarning("Refusing telemetry statistics for run legacy-run: the legacy path already wrote statistics for this session"),
            Times.Once
        );

        var written = await Players.Find(x => x.MissionSessionId == "telemetry-run" && x.PlayerUid == "P1").SingleAsync();
        written.Kills.Direct.Should().Be(1);
        written.TotalShots.Should().Be(1);
        (await pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().BeEmpty();
        logger.Verify(
            x => x.LogWarning("Refusing telemetry statistics for run legacy-run: the legacy path already wrote statistics for this session"),
            Times.Once
        );
    }

    [Fact]
    public async Task Pass_builds_nothing_while_telemetry_has_no_archive()
    {
        await Store("run", 1, ServerSegment(), Received);
        var withoutArchive = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => null);

        (await withoutArchive.Run(Received.AddMinutes(3), CancellationToken.None)).Should().BeEmpty();
        (await Players.CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty)).Should().Be(0);
    }

    [Fact]
    public async Task On_demand_endpoint_sums_the_runs_of_one_mission_and_writes_nothing()
    {
        await Store("first", 1, ServerSegment("first"), Received);
        await Store("second", 1, ServerSegment("second"), Received);

        var response = await new TelemetryStatisticsController(_pass).Compute(["first", "second"]);

        var result = (TelemetryStatisticsResult)((OkObjectResult)response).Value!;
        result.Players["P1"].Kills.Direct.Should().Be(2);
        result.Players["P1"].TotalShots.Should().Be(2);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 2 });
        (await Players.CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty)).Should().Be(0);
    }

    [Fact]
    public async Task Worker_does_nothing_unless_the_setting_enables_it()
    {
        await Store("run", 1, ServerSegment(), DateTime.UtcNow.AddMinutes(-10));
        var logger = new Mock<IUksfLogger>();
        var built = new TaskCompletionSource();
        logger.Setup(x => x.LogInfo("Telemetry statistics built for run run")).Callback(() => built.TrySetResult());

        var off = new TelemetryStatisticsWorker(new ConfigurationBuilder().Build(), _pass, logger.Object);
        await off.StartAsync(CancellationToken.None);
        await off.ExecuteTask!;
        (await Players.CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty)).Should().Be(0);

        var enabled = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string> { [TelemetryStatisticsWorker.EnabledKey] = "true" })
                                                .Build();
        var on = new TelemetryStatisticsWorker(enabled, _pass, logger.Object);
        await on.StartAsync(CancellationToken.None);
        await built.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await on.StopAsync(CancellationToken.None);
        (await Players.CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty)).Should().Be(1);
    }
}
