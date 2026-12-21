using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public sealed class TelemetrySegmentHoleTests : IDisposable
{
    private static readonly DateTime Received = new(2026, 12, 17, 21, 0, 0, DateTimeKind.Utc);
    private readonly string _archive = Path.Combine(Path.GetTempPath(), "telemetry-hole-" + Guid.NewGuid().ToString("N"));
    private readonly IMongoDatabase _database;
    private readonly TelemetryStatisticsPass _pass;
    private readonly IMongoRunner _runner = TestMongo.Start();

    public TelemetrySegmentHoleTests()
    {
        Directory.CreateDirectory(_archive);
        _database = new MongoClient(_runner.ConnectionString).GetDatabase($"hole-{ObjectId.GenerateNewId()}");
        _pass = new TelemetryStatisticsPass(new TelemetryStatisticsStore(_database), () => _archive, Moq.Mock.Of<IUksfLogger>());
    }

    public void Dispose()
    {
        _runner.Dispose();
        Directory.Delete(_archive, true);
    }

    [Fact]
    public async Task An_interior_segment_hole_is_a_gap_until_the_late_segment_arrives()
    {
        await Store(Server(), 1, 1, Received);
        await Store(Client(1), 5, 1, Received.AddSeconds(1));
        await Store(Client(3), 5, 3, Received.AddSeconds(2));

        (await _pass.Run(Received.AddMinutes(3), CancellationToken.None)).Should().Equal("run");
        var holed = await Mission();
        holed.Gaps.Should().Contain(gap => gap.Reason == "segment-missing" && gap.Producer == 5);
        holed.Gaps.Should().Contain(gap => gap.Reason == "producer-missing" && gap.Producer == 9);

        await Store(Client(2), 5, 2, Received.AddMinutes(10));
        (await _pass.Run(Received.AddMinutes(13), CancellationToken.None)).Should().Equal("run");

        var rebuilt = await Mission();
        rebuilt.Gaps.Should().NotContain(gap => gap.Reason == "segment-missing");
        rebuilt.Gaps.Should().Contain(gap => gap.Reason == "producer-missing" && gap.Producer == 9);
    }

    private async Task<MissionStats> Mission() =>
        await _database.GetCollection<MissionStats>("missionStats").Find(x => x.MissionSessionId == "run").SingleAsync();

    private async Task Store(SegmentWriter writer, int producer, int segNo, DateTime received)
    {
        var bytes = writer.Sealed();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await File.WriteAllBytesAsync(Path.Combine(_archive, hash), bytes);
        await _database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = "run",
                ProducerId = producer,
                SegNo = segNo,
                Sha256 = hash,
                ReceivedAt = received
            }
        );
    }

    private static SegmentWriter Server() =>
        new SegmentWriter("run").At(0)
                                .Row(26, 5, 2, "76561198000000000", "Alpha", "client")
                                .Row(26, 9, 3, "76561198000000001", "Bravo", "client")
                                .At(2)
                                .Row(20);

    private static SegmentWriter Client(int segNo) => new SegmentWriter("run", 5, segNo).At(1).Pose("2:1", segNo, 0, 0);
}
