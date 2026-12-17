using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryDeathFixTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void An_unmatched_prior_hit_does_not_suppress_a_collision()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("9:1", "B_Truck_01_transport_F", "WEST")
                              .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                              .Row(9, "3:1", "9:1", "cargo", new[] { "-1" })
                              .At(1)
                              .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "body")
                              .At(8)
                              .Row(5, "3:1", "9:1", "2:1", "vehiclecrash", "Body", 1)
                              .Row(4, "3:1", "9:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["collision"] = 1 });
    }

    [Fact]
    public void A_hit_that_matches_the_wound_still_suppresses_a_collision()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("9:1", "B_Truck_01_transport_F", "WEST")
                              .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                              .Row(9, "3:1", "9:1", "cargo", new[] { "-1" })
                              .At(4)
                              .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "body")
                              .At(5)
                              .Row(5, "3:1", "9:1", "2:1", "vehiclecrash", "Body", 1)
                              .Row(4, "3:1", "9:1", "2:1")
        );

        result.Players["P1"].Kills.Collisions.Should().Be(0);
        result.Players["P1"].Kills.AsVehicleCrew.Should().Be(1);
        result.Players["P1"].KillsByWeapon["arifle_MX_F"].Count.Should().Be(1);
        result.Mission.KillsByMethod.Should().NotContainKey("collision");
    }

    [Fact]
    public void An_unmatched_hit_does_not_supply_the_killing_weapon()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .At(1)
                              .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "body")
                              .At(180)
                              .Row(4, "3:1", "2:1", "2:1")
        );

        result.Players["P1"].Kills.Direct.Should().Be(1);
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
        result.Players["P1"].KillsByWeaponType.Should().BeEmpty();
    }
}
