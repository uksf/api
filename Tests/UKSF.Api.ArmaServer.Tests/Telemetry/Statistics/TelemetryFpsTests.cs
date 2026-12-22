using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryFpsTests
{
    [Fact]
    public void Kind_36_rows_set_average_p1_min_and_max()
    {
        var player = new SegmentWriter(producer: 4).At(0).Row(36, 10, 3).Row(36, 20, 4);
        for (var sample = 0; sample < 99; sample++) player.Row(36, 40, 9);

        var stats = Player(Build(Join("P1", 4), player));

        stats.FpsAverage.Should().Be(3990d / 101);
        stats.FpsP1.Should().Be(20);
        stats.FpsMax.Should().Be(40);
        stats.FpsMin.Should().Be(3);
    }

    [Fact]
    public void A_rejoined_player_uses_kind_36_rows_from_both_producers()
    {
        var stats = Player(
            Build(
                Join("P1", 4).Row(26, 7, 2, "P1", "Alpha", "client"),
                new SegmentWriter(producer: 4).At(0).Row(36, 10, 8).Row(36, 30, 9),
                new SegmentWriter(producer: 7).At(0).Row(36, 20, 6).Row(36, 40, 7)
            )
        );

        stats.FpsAverage.Should().Be(25);
        stats.FpsP1.Should().Be(10);
        stats.FpsMax.Should().Be(40);
        stats.FpsMin.Should().Be(6);
    }

    [Fact]
    public void A_player_with_no_kind_36_row_has_no_fps_value()
    {
        var stats = Player(
            TelemetryKillTests.Build(TelemetryKillTests.Base().At(1).Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", [0, 0, 0]))
        );

        stats.FpsAverage.Should().BeNull();
        stats.FpsP1.Should().BeNull();
        stats.FpsMin.Should().BeNull();
        stats.FpsMax.Should().BeNull();
    }

    [Fact]
    public void Server_and_headless_client_rows_are_not_player_statistics()
    {
        var result = Build(
            new SegmentWriter(producer: 1).At(0)
                                          .Row(26, 1, 2, "", "__SERVER__", "server")
                                          .Row(26, 3, 5, "HC1", "HC", "client")
                                          .Row(26, 8, 5, "76561198000000099", "HC", "headless")
                                          .Row(26, 4, 2, "P1", "Alpha", "client")
                                          .Row(36, 5, 1),
            new SegmentWriter(producer: 3).At(0).Row(36, 7, 2),
            new SegmentWriter(producer: 8).At(0).Row(36, 3, 1),
            new SegmentWriter(producer: 4).At(0).Row(36, 40, 9)
        );

        result.Players.Keys.Should().Equal("P1");
        Player(result).FpsAverage.Should().Be(40);
        Player(result).FpsMin.Should().Be(9);
        Player(result).FpsMax.Should().Be(40);
        Player(result).FpsP1.Should().Be(40);
    }

    [Fact]
    public void A_second_build_gives_the_same_value()
    {
        SegmentWriter[] Rows() => [Join("P1", 4), new SegmentWriter(producer: 4).At(0).Row(36, 10, 8).Row(36, 30, 6)];

        var first = Player(Build(Rows()));
        var second = Player(Build(Rows()));

        second.FpsAverage.Should().Be(first.FpsAverage).And.Be(20);
        second.FpsP1.Should().Be(first.FpsP1).And.Be(10);
        second.FpsMin.Should().Be(first.FpsMin).And.Be(6);
        second.FpsMax.Should().Be(first.FpsMax).And.Be(30);
    }

    [Fact]
    public async Task A_second_save_replaces_the_stored_fps_value()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"fps-stats-{ObjectId.GenerateNewId()}");
        var store = new TelemetryStatisticsStore(database);
        var players = database.GetCollection<PlayerMissionStats>("playerMissionStats");
        await store.Save("run", "old", Result(1, 99, 2, 3), CancellationToken.None);
        await store.Save("run", "new", Result(6, 40, 25, 10), CancellationToken.None);
        await store.Save("run", "new", Result(6, 40, 25, 10), CancellationToken.None);

        var stored = await players.Find(stats => stats.MissionSessionId == "run" && stats.PlayerUid == "P1").SingleAsync();
        stored.FpsMin.Should().Be(6);
        stored.FpsMax.Should().Be(40);
        stored.FpsAverage.Should().Be(25);
        stored.FpsP1.Should().Be(10);
    }

    private static SegmentWriter Join(string uid, int producer) => new SegmentWriter(producer: 1).At(0).Row(26, producer, 2, uid, "Alpha", "client");

    private static TelemetryStatisticsResult Build(params SegmentWriter[] writers) => TelemetryStatistics.Build([writers.SelectMany(writer => writer.Rows())]);

    private static PlayerMissionStats Player(TelemetryStatisticsResult result) => result.Players["P1"];

    private static TelemetryStatisticsResult Result(int min, int max, double average, int p1) =>
        new(
            new Dictionary<string, PlayerMissionStats>
            {
                ["P1"] = new()
                {
                    PlayerUid = "P1",
                    FpsMin = min,
                    FpsMax = max,
                    FpsAverage = average,
                    FpsP1 = p1
                }
            },
            new MissionStats()
        );
}
