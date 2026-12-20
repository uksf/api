using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryDistanceStreamTests
{
    [Fact]
    public void A_hundred_thousand_pose_rows_keep_foot_and_vehicle_distance_and_are_not_retained()
    {
        var writer = Base()
                     .Identity("5:1", "B_MRAP_01_F", "WEST")
                     .Pose("2:1", 0, 0, 0)
                     .At(1)
                     .Pose("2:1", 3, 4, 0)
                     .At(2)
                     .Pose("2:1", 3, 4, 12)
                     .At(3)
                     .Pose("2:1", 503, 4, 12)
                     .At(10)
                     .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                     .At(11)
                     .VehiclePose("5:1", 0, 0, 0)
                     .At(12)
                     .VehiclePose("5:1", 60, 80, 0)
                     .At(14)
                     .Row(10, "2:1")
                     .At(15)
                     .VehiclePose("5:1", 600, 800, 0)
                     .Pose("2:1", 65, 80, 0)
                     .At(16)
                     .Pose("2:1", 65, 90, 0);
        for (var index = 0; index < 100_000; index++) writer.VehiclePose("9:9", index, 0, 0);

        var rows = writer.Rows().ToList();
        rows.Count(x => x.Kind == 0 && x.Id(0) == "9:9").Should().Be(100_000);

        var result = TelemetryStatistics.Build([rows]);
        result.Players["P1"].DistanceOnFoot.Should().Be(27);
        result.Players["P1"].DistanceInVehicle.Should().Be(100);

        var retained = new TelemetryRun(rows);
        retained.Rows.Should().NotBeEmpty();
        retained.Rows.Should().NotContain(x => x.Kind == 0);
    }

    [Fact]
    public void Readers_are_enumerated_only_once()
    {
        var calls = 0;
        var rows = Base().Pose("2:1", 0, 0, 0).At(1).Pose("2:1", 3, 4, 0).Rows().ToList();

        _ = new TelemetryRun(
            [
                () =>
                {
                    calls++;
                    return rows;
                }
            ]
        );

        calls.Should().Be(1);
    }
}
