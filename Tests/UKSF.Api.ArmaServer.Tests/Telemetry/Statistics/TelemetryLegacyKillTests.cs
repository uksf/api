using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryLegacyKillTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void Friendly_civilian_and_captive_deaths_are_direct_kills_like_legacy()
    {
        var result = Build(
            Base()
                .Identity("4:1", "B_Soldier_F", "WEST", "Friend")
                .Identity("10:1", "O_Soldier_F", "CIV", "Prisoner", "", 1)
                .Identity("11:1", "C_man_1", "CIV", "Farmer")
                .At(1)
                .Row(4, "4:1", "2:1", "2:1")
                .Row(4, "10:1", "2:1", "2:1")
                .Row(4, "11:1", "2:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 3 });
        result.Players["P1"]
        .KillsByTargetType["infantry"]
        .Types.Should()
        .Equal(
            new Dictionary<string, int>
            {
                ["B_Soldier_F"] = 1,
                ["O_Soldier_F"] = 1,
                ["C_man_1"] = 1
            }
        );
    }

    [Fact]
    public void A_respawn_self_kill_is_skipped_and_is_not_a_casualty()
    {
        var result = Build(Base().At(1).Row(4, "2:1", "2:1", ""));

        result.Players.Should().NotContainKey("P1");
        result.Mission.CasualtiesBySide.Should().BeEmpty();
    }

    [Fact]
    public void An_uncredited_attacker_uses_the_death_time_ace_instigator_as_an_indirect_kill()
    {
        var result = Build(Base().Identity("20:1", "O_Soldier_F", "EAST", "Other").At(9).Row(4, "3:1", "20:1", "20:1", "2:1", ""));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Indirect = 1 });
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
    }

    [Fact]
    public void An_uncredited_attacker_uses_the_death_time_ace_damage_source_when_the_instigator_is_empty()
    {
        var result = Build(Base().Identity("20:1", "O_Soldier_F", "EAST", "Other").At(9).Row(4, "3:1", "20:1", "20:1", "", "2:1"));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Indirect = 1 });
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
    }

    [Fact]
    public void An_old_player_wound_without_a_death_time_ace_player_is_not_a_kill()
    {
        var result = Build(
            Base()
                .Identity("20:1", "O_Soldier_F", "EAST", "Other")
                .At(1)
                .Row(5, "3:1", "", "2:1", "explosive", "Body", 0.6)
                .At(9)
                .Row(4, "3:1", "20:1", "20:1", "", "")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats());
    }

    [Fact]
    public void A_building_destroyed_by_a_player_is_one_structure_kill_and_not_a_casualty_or_vehicle()
    {
        var result = Build(
            Base()
                .Identity("30:1", "Land_Cargo_House_V1_F", "CIV")
                .Class("Land_Cargo_House_V1_F", "CfgVehicles", "structure")
                .At(1)
                .Row(4, "30:1", "2:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
        result.Players["P1"].KillsByTargetType.Keys.Should().Equal("structure");
        result.Players["P1"].KillsByTargetType["structure"].Count.Should().Be(1);
        result.Players["P1"].KillsByTargetType["structure"].Types.Should().Equal(new Dictionary<string, int> { ["Land_Cargo_House_V1_F"] = 1 });
        result.Mission.VehiclesDestroyed.Should().Be(0);
        result.Mission.CasualtiesBySide.Should().BeEmpty();
    }

    [Fact]
    public void An_ammo_box_destroyed_by_a_player_is_not_a_kill()
    {
        var result = Build(Base().Identity("30:1", "Box_NATO_Ammo_F", "CIV").Class("Box_NATO_Ammo_F", "CfgVehicles", "").At(1).Row(4, "30:1", "2:1", "2:1"));

        result.Players.Should().NotContainKey("P1");
        result.Mission.VehiclesDestroyed.Should().Be(0);
        result.Mission.CasualtiesBySide.Should().BeEmpty();
    }

    [Fact]
    public void A_later_hit_by_another_player_withholds_the_weapon_from_the_killer()
    {
        var result = Build(
            Base()
                .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                .At(1)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "3:1", Target, "head")
                .Shot("12:1", 2, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(2, "3:1", Target, "leg_l")
                .Row(4, "3:1", "2:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
        result.Players["P2"].Kills.Should().BeEquivalentTo(new KillStats());
    }

    [Fact]
    public void A_roadkill_credits_the_instigating_driver_as_a_direct_kill_with_no_weapon()
    {
        var result = Build(Base().Identity("5:1", "B_MRAP_01_F", "WEST").Row(9, "2:1", "5:1", "driver", new[] { "-1" }).At(3).Row(4, "3:1", "5:1", "2:1"));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
    }

    [Fact]
    public void An_empty_motor_vehicle_without_ace_capacity_is_a_destroyed_vehicle_with_no_fuel()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_Truck_01_transport_F", "WEST")
                .Class("B_Truck_01_transport_F", "CfgVehicles", "0")
                .VehiclePose("5:1", 10, 10, 0)
                .At(1)
                .Row(33, "5:1", 1.0, 1, 0)
                .At(2)
                .Row(33, "5:1", 0.5, 1, 0)
                .Row(4, "5:1", "2:1", "2:1")
        );

        result.Mission.VehiclesDestroyed.Should().Be(1);
        result.Mission.CasualtiesBySide.Should().BeEmpty();
        result.Players["P1"].KillsByTargetType.Keys.Should().Equal("vehicle");
        result.Players["P1"].KillsByTargetType["vehicle"].Types.Should().Equal(new Dictionary<string, int> { ["B_Truck_01_transport_F"] = 1 });
        result.Players["P1"].TotalFuelLitres.Should().Be(0);
    }

    [Fact]
    public void A_non_vehicle_object_death_is_neither_a_vehicle_nor_a_casualty()
    {
        var result = Build(Base().Identity("30:1", "Box_NATO_Ammo_F", "CIV").Class("Box_NATO_Ammo_F", "CfgVehicles", "").At(1).Row(4, "30:1", "2:1", "2:1"));

        result.Mission.VehiclesDestroyed.Should().Be(0);
        result.Mission.CasualtiesBySide.Should().BeEmpty();
        result.Players.Should().NotContainKey("P1");
    }
}
