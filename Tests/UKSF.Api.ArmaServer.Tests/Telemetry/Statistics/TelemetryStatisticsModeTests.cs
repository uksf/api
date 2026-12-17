using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Consumers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetryStatisticsModeTests : IDisposable
{
    private const string Key = "Telemetry:Statistics";
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-mode-" + Guid.NewGuid().ToString("N"));
    private readonly string _state = Path.Combine(Path.GetTempPath(), "telemetry-mode-state-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly IMongoRunner _runner = TestMongo.Start();
    private readonly MutableProvider _switch = new();

    public TelemetryStatisticsModeTests()
    {
        Directory.CreateDirectory(_archive);
        Directory.CreateDirectory(_state);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"mode-{ObjectId.GenerateNewId()}");
        _switch.Put("Telemetry:StorageRoot", _archive);
        _switch.Put("Telemetry:StateRoot", _state);
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
        Directory.Delete(_state, true);
    }

    [Fact]
    public async Task Turning_the_switch_off_after_startup_still_writes_no_legacy_raw_or_derived_data()
    {
        _switch.Put(Key, "true");
        await StoreQuietRun();
        var raw = new Mock<IRawEventStore>();
        var stats = TelemetryStatisticsModeSupport.StatsThatAcceptABatch();
        await using var provider = Provider(raw.Object, stats.Object);
        var worker = ActivatorUtilities.CreateInstance<TelemetryStatisticsWorker>(provider);
        await worker.StartAsync(CancellationToken.None);

        _switch.Put(Key, "false");
        var saved = await Saved(TimeSpan.FromSeconds(10));
        await worker.StopAsync(CancellationToken.None);
        await ActivatorUtilities.CreateInstance<ProcessMissionStatsBatchConsumer>(provider).Consume(TelemetryStatisticsModeSupport.Batch());

        saved.Kills.Direct.Should().Be(1);
        raw.Verify(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
        stats.Verify(x => x.GetOrCreateSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        stats.Verify(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>()), Times.Never);
        stats.Verify(x => x.UpdateMissionStatsAsync(It.IsAny<string>(), It.IsAny<MissionStats>()), Times.Never);
    }

    [Fact]
    public async Task Turning_the_switch_on_after_startup_still_writes_legacy_data_and_no_telemetry_data()
    {
        _switch.Put(Key, "false");
        await StoreQuietRun();
        var raw = new Mock<IRawEventStore>();
        var stats = TelemetryStatisticsModeSupport.StatsThatAcceptABatch();
        PlayerMissionStats saved = null;
        stats.Setup(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>()))
             .Callback<string, string, PlayerMissionStats>((_, _, player) => saved = player)
             .Returns(Task.CompletedTask);
        await using var provider = Provider(raw.Object, stats.Object);
        var worker = ActivatorUtilities.CreateInstance<TelemetryStatisticsWorker>(provider);

        _switch.Put(Key, "true");
        await worker.StartAsync(CancellationToken.None);
        var written = await Written(TimeSpan.FromSeconds(10));
        await worker.StopAsync(CancellationToken.None);
        await ActivatorUtilities.CreateInstance<ProcessMissionStatsBatchConsumer>(provider).Consume(TelemetryStatisticsModeSupport.Batch());

        written.Should().BeFalse("a switch captured off at startup must not start the telemetry writer");
        (await Players().CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty)).Should().Be(0);
        raw.Verify(x => x.StoreAsync("run", It.IsAny<List<BsonDocument>>()), Times.Once);
        saved.Should().NotBeNull();
        saved!.TotalShots.Should().Be(1);
        saved.BallisticShots.Should().Be(1);
        saved.WeaponBreakdown["arifle_MX_F"].Shots.Should().Be(1);
    }

    [Fact]
    public async Task A_restart_into_each_mode_is_the_only_way_the_switch_changes()
    {
        await StoreQuietRun();
        _switch.Put(Key, "true");
        var onRaw = new Mock<IRawEventStore>();
        var onStats = new Mock<IMissionStatsService>();
        await using (var on = Provider(onRaw.Object, onStats.Object))
        {
            var worker = ActivatorUtilities.CreateInstance<TelemetryStatisticsWorker>(on);
            await worker.StartAsync(CancellationToken.None);
            var saved = await Saved(TimeSpan.FromSeconds(10));
            await worker.StopAsync(CancellationToken.None);
            await ActivatorUtilities.CreateInstance<ProcessMissionStatsBatchConsumer>(on).Consume(TelemetryStatisticsModeSupport.Batch());
            saved.Kills.Direct.Should().Be(1);
            onRaw.Verify(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
            onStats.Verify(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>()), Times.Never);
        }

        _switch.Put(Key, "false");
        var offRaw = new Mock<IRawEventStore>();
        var offStats = TelemetryStatisticsModeSupport.StatsThatAcceptABatch();
        PlayerMissionStats savedLegacy = null;
        offStats.Setup(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>()))
                .Callback<string, string, PlayerMissionStats>((_, _, player) => savedLegacy = player)
                .Returns(Task.CompletedTask);
        await using var off = Provider(offRaw.Object, offStats.Object);
        await ActivatorUtilities.CreateInstance<ProcessMissionStatsBatchConsumer>(off).Consume(TelemetryStatisticsModeSupport.Batch());

        (await Saved(TimeSpan.FromSeconds(1))).Kills.Direct.Should().Be(1);
        offRaw.Verify(x => x.StoreAsync("run", It.IsAny<List<BsonDocument>>()), Times.Once);
        savedLegacy.Should().NotBeNull();
        savedLegacy!.TotalShots.Should().Be(1);
        savedLegacy.BallisticShots.Should().Be(1);
        savedLegacy.WeaponBreakdown["arifle_MX_F"].Shots.Should().Be(1);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public async Task Mission_start_end_presence_and_fps_still_run_in_either_mode(string enabled)
    {
        _switch.Put(Key, enabled);
        var stats = new Mock<IMissionStatsService>();
        var performance = new Mock<IPerformanceService>();
        var process = new Mock<IGameServerProcessManager>();
        process.Setup(x => x.RecordMissionSessionAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<DateTime?>(), It.IsAny<Func<Task>>()))
               .Returns<int, string, bool, DateTime?, Func<Task>>(async (_, _, _, _, effects) =>
                   {
                       await effects();
                       return true;
                   }
               );
        var servers = new Mock<UKSF.Api.ArmaServer.DataContext.IGameServersContext>();
        servers.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>()))
        .Returns(
            new DomainGameServer
            {
                Id = "server",
                Name = "Main",
                ApiPort = 2303
            }
        );
        await using var provider = Provider(Mock.Of<IRawEventStore>(), stats.Object);
        provider.GetRequiredService<TelemetryStatisticsMode>().Enabled.Should().Be(enabled == "true");
        var handler = new GameServerEventHandler(
            process.Object,
            servers.Object,
            Mock.Of<IPublishEndpoint>(),
            stats.Object,
            performance.Object,
            Mock.Of<IPersistenceSessionsService>(),
            Mock.Of<IUksfLogger>(),
            Mock.Of<UKSF.Api.ArmaServer.Npc.Services.INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );

        await handler.HandleEventAsync(TelemetryStatisticsModeSupport.Event("mission_started"));
        await handler.HandleEventAsync(TelemetryStatisticsModeSupport.Event("mission_ended"));
        await handler.HandleEventAsync(TelemetryStatisticsModeSupport.Event("player_connected", ("uid", "P1"), ("name", "Alpha")));
        await handler.HandleEventAsync(TelemetryStatisticsModeSupport.Event("performance", ("server", new List<object> { 40, 41 })));

        stats.Verify(x => x.HandleMissionStartedAsync("run", "op", "Altis", "Main", It.IsAny<DateTime>()), Times.Once);
        stats.Verify(x => x.HandleMissionEndedAsync("run", It.IsAny<double>(), It.IsAny<DateTime>()), Times.Once);
        stats.Verify(x => x.HandlePlayerConnectedAsync("run", "P1", "Alpha", It.IsAny<DateTime>()), Times.Once);
        performance.Verify(
            x => x.HandlePerformanceEventAsync(
                "run",
                It.Is<List<int>>(fps => fps[0] == 40 && fps[1] == 41),
                It.IsAny<List<HeadlessClientPerformance>>(),
                It.IsAny<List<PlayerPerformance>>()
            ),
            Times.Once
        );
    }

    private ServiceProvider Provider(IRawEventStore raw, IMissionStatsService stats)
    {
        var services = new ServiceCollection();
        ProductionRegistration.Add(services);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Add(_switch.Source).Build());
        services.AddSingleton(Mock.Of<IUksfLogger>());
        services.AddSingleton(stats);
        services.AddSingleton(raw);
        services.AddSingleton<IMongoDatabase>(_database);
        services.AddSingleton<ITelemetryIndex>(new TelemetryMemoryIndex());
        return services.BuildServiceProvider();
    }

    private async Task StoreQuietRun()
    {
        var bytes = TelemetryKillTests.Base()
                                      .At(1)
                                      .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0])
                                      .Hit(1, "3:1", [30, 40, 0], "head")
                                      .Row(4, "3:1", "2:1", "2:1")
                                      .At(2)
                                      .Row(20)
                                      .Sealed();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = "run",
                ProducerId = 1,
                SegNo = 1,
                Sha256 = hash,
                ReceivedAt = DateTime.UtcNow.AddMinutes(-10)
            }
        );
    }

    private IMongoCollection<PlayerMissionStats> Players() => _database.GetCollection<PlayerMissionStats>("playerMissionStats");

    private async Task<bool> Written(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            if (await Players().CountDocumentsAsync(FilterDefinition<PlayerMissionStats>.Empty) > 0) return true;
            await Task.Delay(100);
        }

        return false;
    }

    private async Task<PlayerMissionStats> Saved(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            var saved = await Players().Find(x => x.MissionSessionId == "run" && x.PlayerUid == "P1").FirstOrDefaultAsync();
            if (saved is not null) return saved;
            await Task.Delay(50);
        }

        throw new TimeoutException("telemetry statistics did not persist a direct kill for P1");
    }
}
