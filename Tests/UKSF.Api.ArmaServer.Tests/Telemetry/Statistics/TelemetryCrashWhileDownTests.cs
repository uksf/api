using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryDeathCategoryTests;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryCrashWhileDownTests
{
    [Theory]
    [InlineData(1, "12:1", "")]
    [InlineData(1, "13:1", "13:1")]
    [InlineData(150, "12:1", "")]
    [InlineData(150, "13:1", "13:1")]
    public void A_bump_in_the_vehicle_does_not_take_the_kill_from_the_enemy_who_downed_the_casualty(int downedAt, string killer, string instigator)
    {
        var writer = Squad().Row(9, "2:1", "9:1", "driver", new[] { "-1" }).At(1).Row(5, "12:1", "13:1", "13:1", "B_762x51_Ball", "Body", 0.5);
        if (downedAt == 1) writer.Row(7, "12:1", 1);
        writer.At(30).Row(9, "12:1", "9:1", "cargo", new[] { "0" }).At(60).Row(5, "12:1", "12:1", "", "vehiclecrash", "Body", 0.05);
        if (downedAt > 60) writer.At(downedAt).Row(7, "12:1", 1);
        var result = Build(writer.At(200).Row(4, "12:1", killer, instigator));

        (result.Players.GetValueOrDefault("P1")?.Kills.Collisions ?? 0).Should().Be(0);
        (result.Players["E1"].Kills.Direct + result.Players["E1"].Kills.Indirect).Should().Be(1);
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Fact]
    public void A_crash_that_knocks_a_passenger_out_between_its_own_wounds_is_a_collision()
    {
        var result = Build(
            Squad()
                .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                .Row(9, "12:1", "9:1", "cargo", new[] { "0" })
                .At(3)
                .Row(5, "12:1", "12:1", "", "vehiclecrash", "Body", 0.6)
                .Row(7, "12:1", 1)
                .At(3, 40)
                .Row(5, "12:1", "12:1", "", "vehiclecrash", "Body", 0.6)
                .At(90)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
    }
}
