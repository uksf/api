using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryDistanceSortTests
{
    [Fact]
    public void One_producer_clock_offset_change_is_ten_metres_on_foot_and_twenty_in_a_vehicle()
    {
        var onFoot = new SegmentWriter().At(0)
                                        .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                        .Pose("2:1", 0, 0, 0)
                                        .At(10)
                                        .Pose("2:1", 10, 0, 0)
                                        .Rebase(-20_000)
                                        .At(25)
                                        .Pose("2:1", 5, 0, 0);
        var seated = new SegmentWriter().At(0)
                                        .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                        .Identity("5:1", "B_MRAP_01_F", "WEST")
                                        .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                                        .VehiclePose("5:1", 0, 0, 0)
                                        .At(10)
                                        .VehiclePose("5:1", 20, 0, 0)
                                        .Rebase(-20_000)
                                        .At(25)
                                        .VehiclePose("5:1", 10, 0, 0);

        TelemetryStatistics.Build([onFoot.Rows()]).Players["P1"].DistanceOnFoot.Should().Be(10);
        TelemetryStatistics.Build([seated.Rows()]).Players["P1"].DistanceInVehicle.Should().Be(20);
    }

    [Fact]
    public void Multi_producer_inversion_past_five_seconds_is_thirty_metres()
    {
        var server = new SegmentWriter(producer: 1).At(0)
                                                   .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                                   .Pose("2:1", 0, 0, 0)
                                                   .At(8)
                                                   .Pose("2:1", 20, 0, 0)
                                                   .At(16)
                                                   .Pose("2:1", 30, 0, 0);
        var headless = new SegmentWriter(producer: 2).At(30).Pose("9:9", 0, 0, 0).At(4).Pose("2:1", 10, 0, 0);

        TelemetryStatistics.Build([server.Rows().Concat(headless.Rows())]).Players["P1"].DistanceOnFoot.Should().Be(30);
    }

    [Fact]
    public void Claim_at_the_pose_timestamp_counts_the_new_owner_pose_as_ten_metres()
    {
        var server = new SegmentWriter(producer: 1).At(0).Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1").Row(12, "2:1").Pose("2:1", 0, 0, 0);
        var headless = new SegmentWriter(producer: 2).At(2).Row(12, "2:1").Pose("2:1", 10, 0, 0);

        TelemetryStatistics.Build([server.Rows().Concat(headless.Rows())]).Players["P1"].DistanceOnFoot.Should().Be(10);
    }

    [Fact]
    public void Claim_at_the_pose_timestamp_drops_the_old_owner_pose_and_keeps_ten_metres()
    {
        var server = new SegmentWriter(producer: 1).At(0)
                                                   .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                                   .Row(12, "2:1")
                                                   .Pose("2:1", 0, 0, 0)
                                                   .At(2)
                                                   .Pose("2:1", 50, 0, 0);
        var headless = new SegmentWriter(producer: 2).At(2).Row(12, "2:1").At(3).Pose("2:1", 10, 0, 0);

        TelemetryStatistics.Build([server.Rows().Concat(headless.Rows())]).Players["P1"].DistanceOnFoot.Should().Be(10);
    }
}
