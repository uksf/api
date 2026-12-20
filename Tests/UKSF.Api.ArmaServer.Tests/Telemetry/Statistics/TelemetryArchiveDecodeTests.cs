using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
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

public sealed class TelemetryArchiveDecodeTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-decode-" + Guid.NewGuid().ToString("N"));
    private readonly string _state = Path.Combine(Path.GetTempPath(), "telemetry-decode-state-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetryArchiveDecodeTests()
    {
        Directory.CreateDirectory(_archive);
        Directory.CreateDirectory(_state);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"decode-{ObjectId.GenerateNewId()}");
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
        Directory.Delete(_state, true);
    }

    [Fact]
    public async Task A_short_header_fails_at_decode_and_retries_after_repair()
    {
        await Store("bad-run", Seal("H\tshort\n"), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass();

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "decoding segments");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();

        await Repair("bad-run");
        (await pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().Equal("bad-run");
        (await Players("bad-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Fingerprint.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_short_stamp_fails_at_decode_and_retries_after_repair()
    {
        var opened = new DateTimeOffset(SegmentWriter.Day).ToUnixTimeMilliseconds() + 72_000 * 1000L;
        await Store("bad-run", Seal($"H\trun\t1\tserver\t1\t{opened}\t0\t0\nS\t1\t2\n"), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass();

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "decoding segments");
        (await Build("bad-run")).Should().BeNull();
    }

    [Fact]
    public async Task A_malformed_hit_selection_json_fails_at_decode()
    {
        var opened = new DateTimeOffset(SegmentWriter.Day).ToUnixTimeMilliseconds() + 72_000 * 1000L;
        var text = $"H\trun\t1\tserver\t1\t{opened}\t0\t0\n" +
                   $"S\t2026\t12\t17\t72000\t0\n" +
                   "R\t14\t2:1\tB_Soldier_F\tWEST\tAlpha 1-1\tAlpha\tP1\t\t0\t0\t\n" +
                   "R\t14\t3:1\tO_Soldier_F\tEAST\tOpfor\t\t\t\t0\t0\t\n" +
                   "R\t0\t2:1\t0\t0\t0\t0\t1\t0\t0\t0\t0\tAmovPercMstpSnonWnonDnon\tSTAND\t0\t1\t0\t0\n" +
                   "R\t0\t3:1\t0\t0\t0\t0\t1\t0\t0\t0\t0\tAmovPercMstpSnonWnonDnon\tSTAND\t0\t1\t0\t0\n" +
                   "R\t1\t2:1\t1\tarifle_MX_F\t\tSingle\t30Rnd_65x39_caseless_mag\tB_65x39_Caseless\t0\t0\t0\t0\t0\t900\t\t\n" +
                   "R\t2\t1\t3:1\t30\t40\t0\t\u001e[bad\n";
        await Store("bad-run", Seal(text), Received);
        var pass = Pass();

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().BeEmpty();

        Logged("bad-run", "decoding segments");
    }

    [Fact]
    public async Task A_malformed_known_record_fails_at_decode_and_retries_after_repair()
    {
        var opened = new DateTimeOffset(SegmentWriter.Day).ToUnixTimeMilliseconds() + 72_000 * 1000L;
        await Store("bad-run", Seal($"H\trun\t1\tserver\t1\t{opened}\t0\t0\nS\t2026\t12\t17\t72001\t0\nR\tnot-a-kind\t1\n"), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass();

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "decoding segments");
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();

        await Repair("bad-run");
        (await pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().Equal("bad-run");
        (await Players("bad-run")).Kills.Direct.Should().Be(1);
    }

    [Fact]
    public async Task A_well_formed_unused_kind_is_skipped_and_both_runs_are_written()
    {
        await Store("unused-run", Good().Row(99, "unused", 1).Sealed(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var pass = Pass();

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().BeEquivalentTo("unused-run", "good-run");

        _logger.Verify(x => x.LogError(It.IsAny<string>()), Times.Never);
        (await Players("unused-run")).Kills.Direct.Should().Be(1);
        (await Players("good-run")).Kills.Direct.Should().Be(1);
    }

    [Fact]
    public async Task A_save_side_io_error_is_reported_as_the_save_step_and_retries()
    {
        await Store("bad-run", Good().Sealed(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));
        var saves = 0;
        var pass = Pass(new SaveIoFailsOnce(_database, "bad-run", () => saves++));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        Logged("bad-run", "saving statistics");
        _logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("run bad-run") && message.Contains("reading segments"))), Times.Never);
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Should().BeNull();

        (await pass.Run(Received.AddMinutes(4), CancellationToken.None)).Should().Equal("bad-run");
        (await Players("bad-run")).Kills.Direct.Should().Be(1);
        (await Build("bad-run")).Fingerprint.Should().NotBeNullOrEmpty();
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
        if (store is not null) services.AddSingleton(store);
        return services.BuildServiceProvider().GetRequiredService<TelemetryStatisticsPass>();
    }

    private async Task<PlayerMissionStats> Players(string run) =>
        await _database.GetCollection<PlayerMissionStats>("playerMissionStats").Find(x => x.MissionSessionId == run && x.PlayerUid == "P1").SingleAsync();

    private async Task<TelemetryStatisticsBuild> Build(string run) =>
        await _database.GetCollection<TelemetryStatisticsBuild>("telemetryStatisticsBuilds").Find(x => x.RunId == run).FirstOrDefaultAsync();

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

    private async Task Repair(string run)
    {
        var bytes = Good().Sealed();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
                       .UpdateOneAsync(x => x.RunId == run, Builders<TelemetryEntry>.Update.Set(x => x.Sha256, hash));
    }

    private static byte[] Seal(string text) => TelemetrySegment.Seal(Encoding.UTF8.GetBytes(text));

    private static SegmentWriter Good() =>
        TelemetryKillTests.Base()
                          .At(1)
                          .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0])
                          .Hit(1, "3:1", [30, 40, 0], "head")
                          .Row(5, "3:1", "2:1", "2:1", "bullet", "Head", 1)
                          .Row(4, "3:1", "2:1", "2:1")
                          .At(2)
                          .Row(20);

    private sealed class SaveIoFailsOnce(IMongoDatabase database, string run, Action saved) : TelemetryStatisticsStore(database)
    {
        public override Task Save(string runId, string fingerprint, TelemetryStatisticsResult result, CancellationToken cancellationToken)
        {
            if (runId == run && saved is not null)
            {
                var fail = saved;
                saved = null;
                fail();
                throw new IOException("disk full");
            }

            return base.Save(runId, fingerprint, result, cancellationToken);
        }
    }
}
