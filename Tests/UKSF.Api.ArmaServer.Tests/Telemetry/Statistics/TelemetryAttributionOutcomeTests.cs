using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryAttributionOutcomeTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];
    private static readonly double[] Impact = [400, 300, 0];

    [Fact]
    public void A_shot_then_a_ram_in_the_match_window_is_one_collision_and_has_no_weapon()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_MRAP_01_F", "WEST")
                .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                .At(1)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "3:1", Target, "body")
                .Row(5, "3:1", "2:1", "2:1", "B_65x39_Caseless", "Body", 0.4)
                .At(2)
                .Row(5, "3:1", "5:1", "2:1", "collision", "Body", 1)
                .Row(4, "3:1", "5:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["collision"] = 1 });
    }

    [Fact]
    public void A_fatal_wound_with_no_hit_does_not_reuse_an_earlier_rifle()
    {
        var result = Build(
            Base()
                .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                .At(1)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "3:1", Target, "body")
                .Row(5, "3:1", "2:1", "2:1", "B_65x39_Caseless", "Body", 0.2)
                .At(2)
                .Row(5, "3:1", "12:1", "12:1", "bullet", "Head", 1)
                .Row(4, "3:1", "12:1", "12:1")
        );

        result.Players["P2"].Kills.Direct.Should().Be(1);
        result.Players["P2"].KillsByWeapon.Should().BeEmpty();
        result.Players["P1"].Kills.Direct.Should().Be(0);
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
    }

    [Fact]
    public void A_woundless_tank_keeps_the_hellfire_only_when_an_impact_is_recorded()
    {
        var withImpact = Build(
            Base()
                .Identity("5:1", "O_MBT_02_cannon_F", "EAST")
                .Class("O_MBT_02_cannon_F", "CfgVehicles", "99")
                .Class("ace_hellfire_launcher_drone", "CfgWeapons", "MissileLauncher")
                .Class("ACE_Hellfire_AGM114K_drone", "CfgAmmo", "shotMissile")
                .At(1)
                .Shot("2:1", 1, "ace_hellfire_launcher_drone", "PylonRack", "ACE_Hellfire_AGM114K_drone", Origin)
                .Hit(1, "5:1", Impact, "hull")
                .Row(4, "5:1", "6:1", "2:1")
        );
        var withoutImpact = Build(
            Base().Identity("5:1", "O_MBT_02_cannon_F", "EAST").Class("O_MBT_02_cannon_F", "CfgVehicles", "99").At(1).Row(4, "5:1", "6:1", "2:1")
        );

        withImpact.Players["P1"].KillsByWeapon["ace_hellfire_launcher_drone"].Ammo["ACE_Hellfire_AGM114K_drone"].Should().Be(1);
        withoutImpact.Players["P1"].KillsByWeapon.Should().BeEmpty();
        withoutImpact.Players["P1"].KillsByTargetType["vehicle"].Count.Should().Be(1);
    }

    [Fact]
    public void Crew_of_a_destroyed_vehicle_take_the_vehicle_weapon_and_not_an_older_crew_hit()
    {
        var result = Build(
            Base()
                .Identity("9:1", "O_Truck_02_F", "EAST")
                .Identity("4:1", "O_Soldier_F", "EAST", "Crew")
                .Class("hgun_P07_F", "CfgWeapons", "Handgun")
                .Class("B_9x21_Ball", "CfgAmmo", "shotBullet")
                .Row(9, "4:1", "9:1", "cargo", new[] { "-1" })
                .At(1)
                .Shot("2:1", 1, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin)
                .Hit(1, "4:1", Target, "body")
                .Row(5, "4:1", "2:1", "2:1", "B_9x21_Ball", "Body", 0.2)
                .At(5)
                .Shot("2:1", 2, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(2, "9:1", Target, "hull")
                .Row(4, "9:1", "2:1", "2:1")
                .Row(4, "4:1", "", "")
        );

        result.Players["P1"].Kills.Direct.Should().Be(1);
        result.Players["P1"].KillsByWeapon.Keys.Should().Equal("arifle_MX_F");
        result.Players["P1"].KillsByWeapon["arifle_MX_F"].Count.Should().Be(2);
    }

    [Fact]
    public void One_blast_pairs_each_occupant_impact_and_both_deaths_keep_the_explosive_weapon()
    {
        var result = Build(
            Base()
                .Identity("4:1", "O_Soldier_F", "EAST", "Crew")
                .Class("R_PG32V_F", "CfgAmmo", "shotRocket")
                .At(1)
                .Shot("2:1", 1, "launch_RPG32_F", "RPG32_F", "R_PG32V_F", Origin)
                .Hit(1, "3:1", Target, "spine3")
                .Hit(1, "4:1", Target, "pelvis")
                .Row(5, "3:1", "2:1", "2:1", "R_PG32V_F", "Body", 1)
                .Row(5, "4:1", "2:1", "2:1", "R_PG32V_F", "Body", 1)
                .Row(4, "3:1", "2:1", "2:1")
                .Row(4, "4:1", "2:1", "2:1")
        );

        result.Players["P1"].Kills.Direct.Should().Be(2);
        result.Players["P1"].KillsByWeapon["launch_RPG32_F"].Count.Should().Be(2);
        result.Players["P1"].KillsByWeapon["launch_RPG32_F"].Ammo["R_PG32V_F"].Should().Be(2);
    }

    [Fact]
    public void Repeated_hull_callbacks_from_one_missile_are_one_hit_and_a_later_impact_is_another()
    {
        var repeated = Build(
            Base()
                .Identity("5:1", "O_MBT_02_cannon_F", "EAST")
                .Class("O_MBT_02_cannon_F", "CfgVehicles", "99")
                .Class("M_Scalpel_AT", "CfgAmmo", "shotMissile")
                .At(1)
                .Shot("2:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin)
                .Hit(1, "5:1", Impact, "otochlaven")
                .Hit(1, "5:1", Impact, "otochlaven")
                .Hit(1, "5:1", Impact, "otochlaven")
        );
        var distinct = Build(
            Base()
                .Identity("5:1", "O_MBT_02_cannon_F", "EAST")
                .Class("O_MBT_02_cannon_F", "CfgVehicles", "99")
                .Class("M_Scalpel_AT", "CfgAmmo", "shotMissile")
                .At(1)
                .Shot("2:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin)
                .Hit(1, "5:1", Impact, "otochlaven")
                .At(3)
                .Hit(1, "5:1", new double[] { 420, 300, 0 }, "otocvez")
        );

        repeated.Players["P1"].ExplosiveHits.Should().Be(1);
        distinct.Players["P1"].ExplosiveHits.Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Same_frame_rifle_and_pistol_select_the_instigator_ammo_in_either_input_order(bool pistolFirst)
    {
        var writer = Base()
                     .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                     .Class("hgun_P07_F", "CfgWeapons", "Handgun")
                     .Class("B_9x21_Ball", "CfgAmmo", "shotBullet")
                     .At(1);
        if (pistolFirst) writer.Shot("12:1", 1, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin).Hit(1, "3:1", Target, "body");
        writer.Shot("2:1", pistolFirst ? 2 : 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
              .Hit(pistolFirst ? 2 : 1, "3:1", Target, "head");
        if (!pistolFirst) writer.Shot("12:1", 2, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin).Hit(2, "3:1", Target, "body");
        var result = Build(writer.Row(5, "3:1", "2:1", "2:1", "B_65x39_Caseless", "Head", 1).Row(4, "3:1", "12:1", "12:1"));

        result.Players["P1"].KillsByWeapon.Keys.Should().Equal("arifle_MX_F");
        result.Players["P2"].Kills.Direct.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_explicit_instigator_beats_a_seat_inference_in_either_input_order(bool seatFirst)
    {
        var writer = Base()
                     .Identity("5:1", "B_MRAP_01_hmg_F", "WEST")
                     .Identity("12:1", "B_Soldier_F", "WEST", "Gunner", "P2")
                     .Class("hgun_P07_F", "CfgWeapons", "Handgun")
                     .Class("B_9x21_Ball", "CfgAmmo", "shotBullet")
                     .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                     .Row(9, "12:1", "5:1", "turret", new[] { "0" })
                     .At(1);
        if (seatFirst) writer.Shot("12:1", 1, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin).Hit(1, "3:1", Target, "body");
        writer.Shot("2:1", seatFirst ? 2 : 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
              .Hit(seatFirst ? 2 : 1, "3:1", Target, "head");
        if (!seatFirst) writer.Shot("12:1", 2, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin).Hit(2, "3:1", Target, "body");
        var result = Build(writer.Row(5, "3:1", "5:1", "2:1", "bullet", "Head", 1).Row(4, "3:1", "5:1", "2:1"));

        result.Players["P1"].KillsByWeapon.Keys.Should().Equal("arifle_MX_F");
        result.Players["P2"].Kills.Direct.Should().Be(0);
        result.Players["P2"].KillsByWeapon.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Equal_seat_inferences_are_ambiguous_in_either_input_order(bool reversed)
    {
        var writer = Base()
                     .Identity("5:1", "B_MRAP_01_hmg_F", "WEST")
                     .Identity("12:1", "B_Soldier_F", "WEST", "Gunner", "P2")
                     .Class("hgun_P07_F", "CfgWeapons", "Handgun")
                     .Class("B_9x21_Ball", "CfgAmmo", "shotBullet")
                     .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                     .Row(9, "12:1", "5:1", "turret", new[] { "0" })
                     .At(1);
        if (reversed) writer.Shot("12:1", 1, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin).Hit(1, "3:1", Target, "body");
        writer.Shot("2:1", reversed ? 2 : 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
              .Hit(reversed ? 2 : 1, "3:1", Target, "head");
        if (!reversed) writer.Shot("12:1", 2, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin).Hit(2, "3:1", Target, "body");
        var result = Build(writer.Row(5, "3:1", "5:1", "", "bullet", "Body", 1).Row(4, "3:1", "2:1", "2:1"));

        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["ambiguous"] = 1 });
        result.Players["P1"].Kills.Direct.Should().Be(0);
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
        result.Players["P2"].Kills.Direct.Should().Be(0);
        result.Players["P2"].KillsByWeapon.Should().BeEmpty();
    }

    [Fact]
    public void Uav_control_rows_make_a_player_fired_missile_a_uav_operator_kill()
    {
        var result = Build(
            Base()
                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                .Class("B_UAV_02_dynamicLoadout_F", "CfgVehicles", "99")
                .Class("M_Scalpel_AT", "CfgAmmo", "shotMissile")
                .Row(28, "2:1", "6:1", 3)
                .At(1)
                .Shot("2:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin)
                .Hit(1, "3:1", Target, "spine3")
                .Row(4, "3:1", "6:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["uavOperator"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void A_uav_control_row_opening_just_after_the_shot_still_credits_the_operator()
    {
        var result = Build(
            Base()
                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                .Class("B_UAV_02_dynamicLoadout_F", "CfgVehicles", "99")
                .Class("M_Scalpel_AT", "CfgAmmo", "shotMissile")
                .At(1)
                .Shot("2:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin)
                .Hit(1, "3:1", Target, "spine3")
                .At(1, 250)
                .Row(28, "2:1", "6:1", 3)
                .Row(4, "3:1", "6:1", "2:1")
        );

        result.Players["P1"].Kills.AsUavOperator.Should().Be(1);
        result.Mission.KillsByMethod.Should().ContainKey("uavOperator").WhoseValue.Should().Be(1);
    }

    [Fact]
    public void A_uav_control_row_opening_seconds_after_the_shot_does_not_steal_the_kill()
    {
        var result = Build(
            Base()
                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                .Class("B_UAV_02_dynamicLoadout_F", "CfgVehicles", "99")
                .Class("M_Scalpel_AT", "CfgAmmo", "shotMissile")
                .At(1)
                .Shot("2:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin)
                .Hit(1, "3:1", Target, "spine3")
                .Row(4, "3:1", "6:1", "2:1")
                .At(6)
                .Row(28, "2:1", "6:1", 3)
        );

        result.Players["P1"].Kills.AsUavOperator.Should().Be(0);
        result.Players["P1"].Kills.Direct.Should().Be(1);
    }
}
