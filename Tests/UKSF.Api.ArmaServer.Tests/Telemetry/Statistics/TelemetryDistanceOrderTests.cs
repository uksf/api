using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryDistanceOrderTests
{
    private static SegmentWriter Server() => new SegmentWriter(producer: 1).At(0).Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1");

    private static SegmentWriter Headless() => new SegmentWriter(producer: 2);

    private static TelemetryStatisticsResult Build(SegmentWriter server, SegmentWriter headless) =>
        TelemetryStatistics.Build([server.Rows().Concat(headless.Rows())]);

    [Fact]
    public void Seated_handoff_is_thirty_metres_in_time_order()
    {
        var server = Server()
                     .Identity("5:1", "B_MRAP_01_F", "WEST")
                     .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                     .At(2, 500)
                     .Row(12, "5:1")
                     .At(3)
                     .VehiclePose("5:1", 20, 0, 0)
                     .At(4)
                     .VehiclePose("5:1", 30, 0, 0);
        var headless = Headless().At(1).VehiclePose("5:1", 0, 0, 0).At(2).VehiclePose("5:1", 10, 0, 0);

        Build(server, headless).Players["P1"].DistanceInVehicle.Should().Be(30);
    }

    [Fact]
    public void On_foot_handoff_is_thirty_metres_in_time_order()
    {
        var server = Server().At(2, 500).Row(12, "2:1").At(3).Pose("2:1", 20, 0, 0).At(4).Pose("2:1", 30, 0, 0);
        var headless = Headless().At(1).Pose("2:1", 0, 0, 0).At(2).Pose("2:1", 10, 0, 0);

        Build(server, headless).Players["P1"].DistanceOnFoot.Should().Be(30);
    }

    [Fact]
    public void Server_to_headless_to_server_round_trip_is_fifty_metres()
    {
        var server = Server()
                     .At(1)
                     .Pose("2:1", 0, 0, 0)
                     .At(2)
                     .Pose("2:1", 10, 0, 0)
                     .At(4, 500)
                     .Row(12, "2:1")
                     .At(5)
                     .Pose("2:1", 40, 0, 0)
                     .At(6)
                     .Pose("2:1", 50, 0, 0);
        var headless = Headless().At(2, 500).Row(12, "2:1").At(3).Pose("2:1", 20, 0, 0).At(4).Pose("2:1", 30, 0, 0);

        Build(server, headless).Players["P1"].DistanceOnFoot.Should().Be(50);
    }

    [Fact]
    public void Old_owner_pose_after_the_claim_is_dropped()
    {
        var server = Server().At(2, 500).Row(12, "2:1").At(3).Pose("2:1", 20, 0, 0).At(4).Pose("2:1", 30, 0, 0);
        var headless = Headless().At(1).Pose("2:1", 0, 0, 0).At(2).Pose("2:1", 10, 0, 0).At(3, 500).Pose("2:1", 0, 0, 0);

        Build(server, headless).Players["P1"].DistanceOnFoot.Should().Be(30);
    }

    [Fact]
    public void Anchor_emitted_after_a_newer_sample_still_joins_in_time_order()
    {
        var server = Server().At(10).Pose("9:9", 0, 0, 0).At(6).Pose("2:1", 0, 0, 0).At(11).Pose("2:1", 40, 0, 0);
        var headless = Headless().At(8).Pose("2:1", 10, 0, 0);

        Build(server, headless).Players["P1"].DistanceOnFoot.Should().Be(40);
    }
}
