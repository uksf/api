using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.ArmaServer.Tests.Controllers;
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
        _pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => _archive, Moq.Mock.Of<IUksfLogger>());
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
        first.FpsMin.Should().BeNull();

        await Store("run", 2, LateClientSegment(), Received.AddMinutes(10));
        (await _pass.Run(Received.AddMinutes(13), CancellationToken.None)).Should().Equal("run");
        (await _pass.Run(Received.AddMinutes(14), CancellationToken.None)).Should().BeEmpty();

        var rebuilt = await Players.Find(x => x.MissionSessionId == "run").ToListAsync();
        rebuilt.Should().ContainSingle();
        rebuilt[0].Kills.Direct.Should().Be(1);
        rebuilt[0].TotalShots.Should().Be(2);
        rebuilt[0].TimesUnconscious.Should().Be(1);
        rebuilt[0].FpsMin.Should().BeNull();
        var mission = await _database.GetCollection<MissionStats>("missionStats").Find(x => x.MissionSessionId == "run").SingleAsync();
        mission.TelemetryRun.Should().Be("run");
        mission.TelemetrySegments.Should().Be(2);
        mission.Gaps.Should().BeEmpty();
        var buildIndexes = await _database.GetCollection<TelemetryStatisticsBuild>("telemetryStatisticsBuilds").Indexes.ListAsync();
        var uniqueRunIndex = false;
        while (await buildIndexes.MoveNextAsync())
        {
            foreach (var index in buildIndexes.Current)
            {
                if (index["name"].AsString != "ix_run_id") continue;
                index["unique"].AsBoolean.Should().BeTrue();
                uniqueRunIndex = true;
            }
        }

        uniqueRunIndex.Should().BeTrue();
    }

    [Fact]
    public async Task Pass_builds_nothing_while_telemetry_has_no_archive()
    {
        await Store("run", 1, ServerSegment(), Received);
        var withoutArchive = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => null, Moq.Mock.Of<IUksfLogger>());

        (await withoutArchive.Run(Received.AddMinutes(3), CancellationToken.None)).Should().BeEmpty();
        (await Players.CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty)).Should().Be(0);
    }

    [Fact]
    public async Task On_demand_endpoint_returns_503_while_telemetry_has_no_archive()
    {
        await Store("run", 1, ServerSegment(), Received);
        var withoutArchive = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => null, Moq.Mock.Of<IUksfLogger>());

        var response = await new TelemetryStatisticsController(withoutArchive).Compute(["run"]);

        response.Should().BeOfType<StatusCodeResult>().Which.StatusCode.Should().Be(503);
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
        (await Players.CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty)).Should().Be(0);
    }

    [Fact]
    public async Task Worker_runs_unconditionally_from_production_registration()
    {
        var state = Path.Combine(Path.GetTempPath(), "telemetry-statistics-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(state);
        try
        {
            await Store("run", 1, ServerSegment(), DateTime.UtcNow.AddMinutes(-10));
            var logger = new Mock<IUksfLogger>();
            var built = new TaskCompletionSource();
            logger.Setup(x => x.LogInfo("Telemetry statistics built for run run")).Callback(() => built.TrySetResult());

            var services = new ServiceCollection();
            ProductionRegistration.Add(services);
            services.AddSingleton<IConfiguration>(
                new ConfigurationBuilder().AddInMemoryCollection(
                                              new Dictionary<string, string> { ["Telemetry:StorageRoot"] = _archive, ["Telemetry:StateRoot"] = state }
                                          )
                                          .Build()
            );
            services.AddSingleton(logger.Object);
            services.AddSingleton<IMongoDatabase>(_database);
            services.AddSingleton<ITelemetryIndex>(new TelemetryMemoryIndex());
            await using var provider = services.BuildServiceProvider();

            var worker = ActivatorUtilities.CreateInstance<TelemetryStatisticsWorker>(provider);
            await worker.StartAsync(CancellationToken.None);
            await built.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await worker.StopAsync(CancellationToken.None);

            var saved = await Players.Find(x => x.MissionSessionId == "run" && x.PlayerUid == "P1").SingleAsync();
            saved.Kills.Direct.Should().Be(1);
        }
        finally
        {
            Directory.Delete(state, true);
        }
    }

    [Fact]
    public async Task A_base_format_marker_rebuilds_once_with_corrected_totals_and_both_stamps()
    {
        var writer = ServerSegment("stale");
        var bytes = writer.Sealed();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = "stale",
                ProducerId = 1,
                SegNo = 1,
                Sha256 = hash,
                ReceivedAt = Received
            }
        );
        var marker = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"1/1/{hash}")));
        await _database.GetCollection<TelemetryStatisticsBuild>("telemetryStatisticsBuilds")
                       .InsertOneAsync(
                           new TelemetryStatisticsBuild
                           {
                               RunId = "stale",
                               Fingerprint = marker,
                               Players = ["P1"],
                               BuiltAt = Received
                           }
                       );
        await Players.InsertOneAsync(
            new PlayerMissionStats
            {
                MissionSessionId = "stale",
                PlayerUid = "P1",
                TotalShots = 0,
                Kills = new KillStats()
            }
        );
        await _database.GetCollection<MissionStats>("missionStats").InsertOneAsync(new MissionStats { MissionSessionId = "stale", VehiclesDestroyed = 4 });

        (await _pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("stale");
        var stats = await Players.Find(x => x.MissionSessionId == "stale" && x.PlayerUid == "P1").SingleAsync();
        stats.Kills.Direct.Should().Be(1);
        stats.TotalShots.Should().Be(1);
        var mission = await _database.GetCollection<MissionStats>("missionStats").Find(x => x.MissionSessionId == "stale").SingleAsync();
        mission.VehiclesDestroyed.Should().Be(0);
        mission.TelemetryRun.Should().Be("stale");
        mission.TelemetrySegments.Should().Be(1);

        (await _pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().BeEmpty();
    }
}
