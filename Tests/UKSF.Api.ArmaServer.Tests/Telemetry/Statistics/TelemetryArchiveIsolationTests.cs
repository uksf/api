using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Core;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetryArchiveIsolationTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-isolation-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetryArchiveIsolationTests()
    {
        Directory.CreateDirectory(_archive);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"isolation-{ObjectId.GenerateNewId()}");
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
    }

    [Fact]
    public async Task A_corrupt_archive_is_logged_and_the_sibling_run_is_still_written()
    {
        var logger = new Mock<IUksfLogger>();
        var pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => _archive, logger.Object);
        await Store("bad-run", "not-a-segment"u8.ToArray(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("run bad-run") && message.Contains("reading segments"))), Times.Once);
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await _database.GetCollection<PlayerMissionStats>("playerMissionStats").Find(x => x.MissionSessionId == "bad-run").AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task A_malformed_known_record_is_a_decode_failure_and_the_sibling_run_is_still_written()
    {
        var logger = new Mock<IUksfLogger>();
        var pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => _archive, logger.Object);
        await Store("bad-run", TelemetrySegment.Seal("H\tx\tbad\tx\tx\tx\tx\tx\n"u8.ToArray()), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("run bad-run") && message.Contains("decoding segments"))), Times.Once);
        (await Players("good-run")).Kills.Direct.Should().Be(1);
    }

    [Fact]
    public async Task A_save_failure_is_logged_and_the_sibling_run_is_still_written()
    {
        var logger = new Mock<IUksfLogger>();
        var pass = new TelemetryStatisticsPass(new SaveFailsFor(_database, "bad-run"), () => _archive, logger.Object);
        await Store("bad-run", Good().Sealed(), Received);
        await Store("good-run", Good().Sealed(), Received.AddSeconds(1));

        (await pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("good-run");

        logger.Verify(x => x.LogError("Telemetry statistics run bad-run failed while saving statistics: write failed"), Times.Once);
        (await Players("good-run")).Kills.Direct.Should().Be(1);
        (await _database.GetCollection<PlayerMissionStats>("playerMissionStats").Find(x => x.MissionSessionId == "bad-run").AnyAsync()).Should().BeFalse();
    }

    private async Task<PlayerMissionStats> Players(string run) =>
        await _database.GetCollection<PlayerMissionStats>("playerMissionStats").Find(x => x.MissionSessionId == run && x.PlayerUid == "P1").SingleAsync();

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

    private static SegmentWriter Good() =>
        TelemetryKillTests.Base()
                          .At(1)
                          .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0])
                          .Hit(1, "3:1", [30, 40, 0], "head")
                          .Row(4, "3:1", "2:1", "2:1")
                          .At(2)
                          .Row(20);

    private sealed class SaveFailsFor(IMongoDatabase database, string run) : TelemetryStatisticsStore(database)
    {
        public override Task Save(string runId, string fingerprint, TelemetryStatisticsResult result, CancellationToken cancellationToken) =>
            runId == run ? throw new InvalidOperationException("write failed") : base.Save(runId, fingerprint, result, cancellationToken);
    }
}
