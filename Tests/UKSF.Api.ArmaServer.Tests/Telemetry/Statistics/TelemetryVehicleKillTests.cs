using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryVehicleKillTests
{
    private const string Truck = "O_Truck_02_transport_F";
    private static readonly string[] DriverPath = ["-1"];
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    private static SegmentWriter Vehicle() =>
        Base()
            .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
            .Identity("5:1", Truck, "CIV")
            .Class(Truck, "CfgVehicles", "100")
            .Class("launch_NLAW_F", "CfgWeapons", "MissileLauncher");

    private static SegmentWriter DrivenBy(string driver) => Vehicle().Row(9, driver, "5:1", "driver", DriverPath);

    private static SegmentWriter Hit(SegmentWriter writer) =>
        writer.At(60).Shot("2:1", 1, "launch_NLAW_F", "NLAW_F", "M_NLAW_AT_F", Origin).Hit(1, "5:1", Target, "hull");

    private static SegmentWriter Destroyed(SegmentWriter writer) => writer.Row(4, "5:1", "2:1", "2:1");

    private static void ShouldBeANormalKill(TelemetryStatisticsResult result)
    {
        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
        result.Players["P1"].KillsByTargetType["vehicle"].Types.Should().Equal(new Dictionary<string, int> { [Truck] = 1 });
        result.Mission.VehiclesDestroyed.Should().Be(1);
    }

    private static void ShouldCountOnlyAs(TelemetryStatisticsResult result, KillStats kills)
    {
        result.Players["P1"].Kills.Should().BeEquivalentTo(kills);
        result.Players["P1"].KillsByTargetType.Should().BeEmpty();
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
        result.Mission.VehiclesDestroyed.Should().Be(1);
    }

    [Fact]
    public void An_enemy_crewed_vehicle_is_a_normal_kill()
    {
        var result = Build(Destroyed(Hit(DrivenBy("3:1"))));

        ShouldBeANormalKill(result);
        result.Players["P1"].KillsByWeapon["launch_NLAW_F"].Count.Should().Be(1);
    }

    [Fact]
    public void A_vehicle_crewed_by_the_attackers_side_is_friendly_fire()
    {
        ShouldCountOnlyAs(Build(Destroyed(Hit(DrivenBy("12:1")))), new KillStats { FriendlyFire = 1 });
    }

    [Fact]
    public void A_friendly_passenger_in_an_enemy_driven_vehicle_does_not_make_it_friendly_fire()
    {
        ShouldBeANormalKill(Build(Destroyed(Hit(DrivenBy("3:1").At(5).Row(9, "12:1", "5:1", "cargo", DriverPath)))));
    }

    [Fact]
    public void A_vehicle_nobody_ever_crewed_is_an_empty_vehicle()
    {
        ShouldCountOnlyAs(Build(Destroyed(Hit(Vehicle()))), new KillStats { EmptyVehicles = 1 });
    }

    [Fact]
    public void A_vehicle_abandoned_before_the_attack_is_an_empty_vehicle()
    {
        ShouldCountOnlyAs(Build(Destroyed(Hit(DrivenBy("3:1").At(10).Row(10, "3:1")))), new KillStats { EmptyVehicles = 1 });
    }

    [Fact]
    public void A_vehicle_whose_crew_was_deleted_is_an_empty_vehicle()
    {
        ShouldCountOnlyAs(Build(Destroyed(Hit(DrivenBy("3:1").At(10).Row(29, "3:1")))), new KillStats { EmptyVehicles = 1 });
    }

    [Fact]
    public void A_crew_killed_by_the_same_blast_still_counts_as_crew()
    {
        var result = Build(Destroyed(DrivenBy("3:1").At(60).Row(4, "3:1", "2:1", "2:1").At(61)));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 2 });
        result.Players["P1"].KillsByTargetType["vehicle"].Count.Should().Be(1);
    }

    [Fact]
    public void A_vehicle_hit_while_crewed_that_burns_out_later_is_a_normal_kill()
    {
        ShouldBeANormalKill(Build(Destroyed(Hit(DrivenBy("3:1")).At(62).Row(10, "3:1").At(120))));
    }

    [Fact]
    public void Summed_runs_add_their_empty_vehicles()
    {
        var run = Destroyed(Vehicle().At(60)).Rows().ToList();

        TelemetryStatistics.Build([run, run]).Players["P1"].Kills.EmptyVehicles.Should().Be(2);
    }
}
