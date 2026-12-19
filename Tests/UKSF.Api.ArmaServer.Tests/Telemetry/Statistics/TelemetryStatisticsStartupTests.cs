using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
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

public sealed class TelemetryStatisticsStartupTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "telemetry-startup-" + Guid.NewGuid().ToString("N"));

    public TelemetryStatisticsStartupTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public async Task Statistics_on_with_no_usable_archive_keeps_the_raw_batch_and_writes_no_legacy_totals()
    {
        var archive = Path.Combine(_root, "archive");
        File.WriteAllText(archive, "not a directory");
        var config = Config(archive, "", "true");
        var startup = new TelemetryStartup(new TelemetryService(new TelemetryMemoryIndex(), config));
        var raw = new Mock<IRawEventStore>();
        raw.Setup(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>())).Returns(Task.CompletedTask);
        var stats = TelemetryStatisticsModeSupport.StatsThatAcceptABatch();

        await startup.StartAsync(CancellationToken.None);
        await Consume(config, raw, stats);
        await startup.StopAsync(CancellationToken.None);

        raw.Verify(x => x.StoreAsync("run", It.Is<List<BsonDocument>>(events => events.Count == 1)), Times.Once);
        stats.Verify(x => x.GetOrCreateSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
        stats.Verify(x => x.UpdatePlayerStatsAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<PlayerMissionStats>()), Times.Never);
        stats.Verify(x => x.UpdateMissionStatsAsync(It.IsAny<string>(), It.IsAny<MissionStats>()), Times.Never);
    }

    [Theory]
    [InlineData("false")]
    [InlineData(null)]
    public async Task Statistics_off_or_absent_starts_without_roots_and_writes_the_legacy_batch(string mode)
    {
        var config = Config("", "", mode);
        var startup = new TelemetryStartup(new TelemetryService(new TelemetryMemoryIndex(), config));
        var raw = new Mock<IRawEventStore>();
        var stats = TelemetryStatisticsModeSupport.StatsThatAcceptABatch();

        await startup.StartAsync(CancellationToken.None);
        await Consume(config, raw, stats);
        await startup.StopAsync(CancellationToken.None);

        raw.Verify(x => x.StoreAsync("run", It.IsAny<List<BsonDocument>>()), Times.Once);
        stats.Verify(x => x.GetOrCreateSessionAsync("run", "op", "Altis", It.IsAny<DateTime>()), Times.Once);
    }

    private static Task Consume(IConfiguration config, Mock<IRawEventStore> raw, Mock<IMissionStatsService> stats) =>
        new ProcessMissionStatsBatchConsumer(stats.Object, raw.Object, [], Mock.Of<IUksfLogger>(), new TelemetryStatisticsMode(config)).Consume(
            TelemetryStatisticsModeSupport.Batch()
        );

    private static IConfiguration Config(string archive, string state, string statistics)
    {
        var values = new Dictionary<string, string>();
        if (archive.Length > 0) values["Telemetry:StorageRoot"] = archive;
        if (state.Length > 0) values["Telemetry:StateRoot"] = state;
        if (statistics is not null) values["Telemetry:Statistics"] = statistics;
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }
}
