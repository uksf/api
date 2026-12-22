using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetryProductionFailureTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-prod-" + Guid.NewGuid().ToString("N"));
    private readonly string _state = Path.Combine(Path.GetTempPath(), "telemetry-prod-state-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetryProductionFailureTests()
    {
        Directory.CreateDirectory(_archive);
        Directory.CreateDirectory(_state);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"prod-{ObjectId.GenerateNewId()}");
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
        Directory.Delete(_state, true);
    }

    [Fact]
    public async Task A_missing_file_is_logged_and_a_retry_after_it_arrives_writes_the_run()
    {
        await Entry("bad-run", "missing-segment", Received);
        await Store("good-run", Good(), Received.AddSeconds(1));
        var pass = Pass();

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "reading segments");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();

        var bytes = Good().Sealed();
        await File.WriteAllBytesAsync(Path.Combine(_archive, "missing-segment"), bytes);
        await ReplaceHash("bad-run", bytes);
        (await pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().Equal("bad-run");
        (await Players("bad-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Fingerprint.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Corrupt_gzip_is_logged_and_a_repaired_archive_is_rebuilt()
    {
        await Store("bad-run", "not-a-segment"u8.ToArray(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass();

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "reading segments");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();

        var bytes = Good().Sealed();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
                       .UpdateOneAsync(x => x.RunId == "bad-run", Builders<TelemetryEntry>.Update.Set(x => x.Sha256, hash));
        (await pass.Run(Received.AddMinutes(7), CancellationToken.None)).Should().Equal("bad-run");
        (await Players("bad-run")).Kills.Direct.Should().Be(1);
    }

    [Fact]
    public async Task A_failed_save_is_logged_and_a_retry_writes_the_run()
    {
        await Store("bad-run", Good().Sealed(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var saves = 0;
        var pass = Pass(new SaveFailsOnce(_database, "bad-run", () => saves++));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "saving statistics");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();

        (await pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().Equal("bad-run");
        (await Players("bad-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Fingerprint.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task An_empty_segment_list_is_logged_and_the_next_run_is_still_written()
    {
        await Store("bad-run", Good().Sealed(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass(new EmptySegments(_database, "bad-run"));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "reading segments");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();
    }

    [Fact]
    public async Task A_failed_segment_lookup_is_logged_and_the_next_run_is_still_written()
    {
        await Store("bad-run", Good().Sealed(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass(new LookupFails(_database, "bad-run"));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "listing segments");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();
    }

    [Fact]
    public async Task A_failed_build_marker_lookup_is_logged_and_the_next_run_is_still_written()
    {
        await Store("bad-run", Good().Sealed(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass(new MarkerFails(_database, "bad-run"));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "reading the build marker");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();
    }

    [Fact]
    public async Task Cancellation_escapes_the_per_run_boundary()
    {
        await Store("bad-run", Good().Sealed(), Received);
        var pass = Pass(new Cancels(_database));

        var act = () => pass.Run(Received.AddMinutes(3), CancellationToken.None);

        await act.Should().ThrowAsync<OperationCanceledException>();
        _logger.Verify(x => x.LogError(It.IsAny<string>()), Times.Never);
    }

    private void Logged(string run, string step) =>
        _logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains($"run {run}") && message.Contains(step))), Times.Once);

    private TelemetryStatisticsPass Pass(TelemetryStatisticsStore store = null)
    {
        var services = new ServiceCollection();
        ProductionRegistration.Add(services);
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder().AddInMemoryCollection(
                                          new Dictionary<string, string> { ["Telemetry:StorageRoot"] = _archive, ["Telemetry:StateRoot"] = _state }
                                      )
                                      .Build()
        );
        services.AddSingleton<IUksfLogger>(_logger.Object);
        services.AddSingleton<IMongoDatabase>(_database);
        services.AddSingleton<ITelemetryIndex>(new TelemetryMemoryIndex());
        if (store is not null) services.AddSingleton<TelemetryStatisticsStore>(store);
        return services.BuildServiceProvider().GetRequiredService<TelemetryStatisticsPass>();
    }

    private async Task<PlayerMissionStats> Players(string run) =>
        await _database.GetCollection<PlayerMissionStats>("playerMissionStats").Find(x => x.MissionSessionId == run && x.PlayerUid == "P1").SingleAsync();

    private async Task<TelemetryStatisticsBuild> Build(string run) =>
        await _database.GetCollection<TelemetryStatisticsBuild>("telemetryStatisticsBuilds").Find(x => x.RunId == run).FirstOrDefaultAsync();

    private Task Store(string run, SegmentWriter writer, DateTime received) => Store(run, writer.Sealed(), received);

    private async Task Store(string run, byte[] bytes, DateTime received)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = run,
                ProducerId = 1,
                SegNo = 1,
                Sha256 = hash,
                ReceivedAt = received
            }
        );
    }

    private async Task Entry(string run, string hash, DateTime received) =>
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = run,
                ProducerId = 1,
                SegNo = 1,
                Sha256 = hash,
                ReceivedAt = received
            }
        );

    private async Task ReplaceHash(string run, byte[] bytes)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        File.Move(Path.Combine(_archive, "missing-segment"), Path.Combine(_archive, hash), true);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
                       .UpdateOneAsync(x => x.RunId == run, Builders<TelemetryEntry>.Update.Set(x => x.Sha256, hash));
    }

    private static SegmentWriter Good() =>
        TelemetryKillTests.Base()
                          .At(1)
                          .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0])
                          .Hit(1, "3:1", [30, 40, 0], "head")
                          .Row(5, "3:1", "2:1", "2:1", "bullet", "Head", 1)
                          .Row(4, "3:1", "2:1", "2:1")
                          .At(2)
                          .Row(20);

    private sealed class SaveFailsOnce(IMongoDatabase database, string run, Action saved) : TelemetryStatisticsStore(database)
    {
        public override Task Save(string runId, string fingerprint, TelemetryStatisticsResult result, CancellationToken cancellationToken)
        {
            if (runId == run && saved is not null)
            {
                var fail = saved;
                saved = null;
                fail();
                throw new InvalidOperationException("write failed");
            }

            return base.Save(runId, fingerprint, result, cancellationToken);
        }
    }

    private sealed class EmptySegments(IMongoDatabase database, string run) : TelemetryStatisticsStore(database)
    {
        public override Task<List<TelemetryEntry>> Segments(string runId, CancellationToken cancellationToken) =>
            runId == run ? Task.FromResult(new List<TelemetryEntry>()) : base.Segments(runId, cancellationToken);
    }

    private sealed class LookupFails(IMongoDatabase database, string run) : TelemetryStatisticsStore(database)
    {
        public override Task<List<TelemetryEntry>> Segments(string runId, CancellationToken cancellationToken) =>
            runId == run ? throw new InvalidOperationException("segment lookup failed") : base.Segments(runId, cancellationToken);
    }

    private sealed class MarkerFails(IMongoDatabase database, string run) : TelemetryStatisticsStore(database)
    {
        public override Task<TelemetryStatisticsBuild> Build(string runId, CancellationToken cancellationToken) =>
            runId == run ? throw new InvalidOperationException("marker lookup failed") : base.Build(runId, cancellationToken);
    }

    private sealed class Cancels(IMongoDatabase database) : TelemetryStatisticsStore(database)
    {
        public override Task<List<TelemetryEntry>> Segments(string runId, CancellationToken cancellationToken) => throw new OperationCanceledException();
    }
}
