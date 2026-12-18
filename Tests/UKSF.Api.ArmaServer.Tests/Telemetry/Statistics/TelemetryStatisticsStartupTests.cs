using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaServer.Consumers;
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
    public async Task Statistics_mode_with_usable_roots_starts_and_consumes_no_legacy_batch()
    {
        var archive = Path.Combine(_root, "archive");
        var state = Path.Combine(_root, "state");
        Directory.CreateDirectory(archive);
        Directory.CreateDirectory(state);
        var config = Config(archive, state, "true");
        var startup = new TelemetryStartup(new TelemetryService(new TelemetryMemoryIndex(), config));
        var raw = new Mock<IRawEventStore>();
        var stats = TelemetryStatisticsModeSupport.StatsThatAcceptABatch();

        await startup.StartAsync(CancellationToken.None);
        await Consume(config, raw, stats);
        await startup.StopAsync(CancellationToken.None);

        raw.Verify(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
        stats.Verify(x => x.GetOrCreateSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Theory]
    [InlineData("storage")]
    [InlineData("state")]
    [InlineData("overlap")]
    public async Task Statistics_mode_refuses_an_unusable_archive_and_consumes_no_batch(string fault)
    {
        var archive = Path.Combine(_root, fault, "archive");
        var state = fault == "overlap" ? Path.Combine(archive, "state") : Path.Combine(_root, fault, "state");
        if (fault == "storage") Directory.CreateDirectory(state);
        else if (fault == "overlap") Directory.CreateDirectory(state);
        else Directory.CreateDirectory(archive);
        var config = Config(fault == "storage" ? "" : archive, fault == "state" ? "" : state, "true");
        var startup = new TelemetryStartup(new TelemetryService(new TelemetryMemoryIndex(), config));
        var raw = new Mock<IRawEventStore>();
        var stats = TelemetryStatisticsModeSupport.StatsThatAcceptABatch();

        var refused = fault switch
        {
            "storage" => "Telemetry:StorageRoot is missing",
            "state"   => "Telemetry:StateRoot is missing",
            _         => "Telemetry archive overlaps the telemetry state root"
        };
        (await FluentActions.Awaiting(() => startup.StartAsync(CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Be(refused);
        raw.Verify(x => x.StoreAsync(It.IsAny<string>(), It.IsAny<List<BsonDocument>>()), Times.Never);
        stats.Verify(x => x.GetOrCreateSessionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()), Times.Never);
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
