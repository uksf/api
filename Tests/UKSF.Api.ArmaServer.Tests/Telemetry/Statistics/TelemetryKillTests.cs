using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryKillTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    internal static SegmentWriter Base() =>
        new SegmentWriter().At(0)
                           .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                           .Identity("3:1", "O_Soldier_F", "EAST", "Enemy")
                           .Pose("3:1", 0, 0, 0)
                           .Class("arifle_MX_F", "CfgWeapons", "AssaultRifle")
                           .Class("B_65x39_Caseless", "CfgAmmo", "shotBullet")
                           .Class("M_Scalpel_AT", "CfgAmmo", "shotMissile");

    internal static TelemetryStatisticsResult Build(SegmentWriter writer) => TelemetryStatistics.Build([writer.Rows()]);

    [Fact]
    public void Direct_kill_credits_the_shooter_with_weapon_ammo_type_and_target()
    {
        var result = Build(
            Base()
                .At(1)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "3:1", Target, "head")
                .Row(5, "3:1", "2:1", "2:1", "bullet", "Head", 0.8)
                .Row(4, "3:1", "2:1", "2:1")
        );

        var stats = result.Players["P1"];
        stats.Kills.Direct.Should().Be(1);
        stats.Kills.Indirect.Should().Be(0);
        stats.KillsByWeapon["arifle_MX_F"].Ammo.Should().Equal(new Dictionary<string, int> { ["B_65x39_Caseless"] = 1 });
        stats.KillsByWeaponType.Should().Equal(new Dictionary<string, int> { ["AssaultRifle"] = 1 });
        stats.KillsByTargetType["infantry"].Types.Should().Equal(new Dictionary<string, int> { ["O_Soldier_F"] = 1 });
        stats.TotalDamageDealt.Should().Be(0.8);
        stats.DamageDealtByAmmo.Should().Equal(new Dictionary<string, double> { ["bullet"] = 0.8 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1, ["armedUnverified"] = 1 });
        result.Mission.CasualtiesBySide["EAST"].Should().BeEquivalentTo(new CasualtyStats { Killed = 1, Wounded = 1 });
    }

    [Fact]
    public void Vehicle_crew_kill_credits_the_gunner_as_crew()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_MRAP_01_hmg_F", "WEST")
                .Class("B_127x99_Ball", "CfgAmmo", "shotBullet")
                .Row(9, "2:1", "5:1", "turret", new[] { "0" })
                .At(1)
                .Shot("2:1", 1, "HMG_127", "500Rnd_127x99_mag", "B_127x99_Ball", Origin)
                .Hit(1, "3:1", Target, "spine3")
                .Row(5, "3:1", "2:1", "2:1", "bullet", "Body", 1)
                .Row(4, "3:1", "5:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsVehicleCrew = 1 });
        result.Players["P1"].KillsByWeapon["HMG_127"].Count.Should().Be(1);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["vehicleCrew"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void Uav_kill_credits_the_operator_stamped_on_the_shot()
    {
        var result = Build(
            Base()
                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                .Identity("7:1", "B_UAV_AI", "WEST")
                .Row(9, "7:1", "6:1", "turret", new[] { "0" })
                .At(1)
                .Shot("7:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin, "2:1")
                .Hit(1, "3:1", Target, "spine3")
                .Row(4, "3:1", "6:1", "7:1")
        );

        var stats = result.Players["P1"];
        stats.Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        stats.TotalShots.Should().Be(1);
        stats.ExplosiveShots.Should().Be(1);
        stats.TotalHits.Should().Be(1);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["uavOperator"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void Uav_kill_without_a_shot_credits_the_operator_holding_the_control_interval()
    {
        var result = Build(
            Base()
                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                .Identity("7:1", "B_UAV_AI", "WEST")
                .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                .Row(28, "2:1", "6:1", 2)
                .At(5)
                .Row(4, "3:1", "6:1", "7:1")
                .At(6)
                .Row(28, "2:1", "6:1", 0)
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
    }

    [Fact]
    public void Zeus_remote_control_kill_counts_to_the_ai_unit_and_not_the_zeus_player()
    {
        var result = Build(
            Base()
                .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                .Row(28, "2:1", "8:1", 1)
                .At(1)
                .Identity("8:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                .Shot("8:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "3:1", Target, "head")
                .Row(4, "3:1", "8:1", "8:1")
                .At(2)
                .Row(28, "2:1", "8:1", 0)
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["zeusRemoteControl"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void Friendly_civilian_and_captive_deaths_are_their_own_lines_and_never_headline_kills()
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

        result.Players["P1"]
        .Kills.Should()
        .BeEquivalentTo(
            new KillStats
            {
                FriendlyFire = 1,
                Captives = 1,
                Civilians = 1
            }
        );
        result.Players["P1"].KillsByTargetType.Should().BeEmpty();
        result.Mission.KillsByMethod.Should()
        .Equal(
            new Dictionary<string, int>
            {
                ["friendlyFire"] = 1,
                ["captives"] = 1,
                ["civilians"] = 1
            }
        );
    }

    [Fact]
    public void Self_kill_is_a_death_credited_to_nobody()
    {
        var result = Build(Base().At(1).Row(4, "2:1", "2:1", "2:1"));

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["self"] = 1 });
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Fact]
    public void Unconscious_player_who_respawns_is_the_enemy_wounders_kill()
    {
        var result = Build(
            Base()
                .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                .Pose("12:1", 0, 0, 0)
                .Identity("13:1", "O_Soldier_F", "EAST", "Red", "E1")
                .At(1)
                .Row(5, "12:1", "13:1", "13:1", "bullet", "LeftLeg", 0.5)
                .At(2)
                .Row(7, "12:1", 1)
                .At(60)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats { Indirect = 1 });
        result.Players["P2"].TimesUnconscious.Should().Be(1);
        result.Players["P2"].WoundsByBodyPart.Should().Equal(new Dictionary<string, int> { ["leftleg"] = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void Unconscious_player_who_respawns_after_a_friendly_wound_goes_to_the_scripted_bucket()
    {
        var result = Build(
            Base()
                .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                .At(1)
                .Row(5, "12:1", "2:1", "2:1", "bullet", "Body", 0.5)
                .At(2)
                .Row(7, "12:1", 1)
                .At(60)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["scripted"] = 1 });
    }

    [Fact]
    public void Vehicle_killer_with_no_instigator_is_a_collision_credited_to_its_driver_outside_the_headline()
    {
        var result = Build(Base().Identity("5:1", "B_MRAP_01_F", "WEST").Row(9, "2:1", "5:1", "driver", new[] { "-1" }).At(3).Row(4, "3:1", "5:1", ""));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["collision"] = 1 });
    }

    [Fact]
    public void A_vehicle_kill_with_no_wound_keeps_one_explosive_hit_and_its_weapon()
    {
        var impact = new double[] { 400, 300, 0 };
        var result = Build(
            Base()
                .Identity("5:1", "O_MBT_02_cannon_F", "EAST")
                .Class("O_MBT_02_cannon_F", "CfgVehicles", "99")
                .Class("ace_hellfire_launcher_drone", "CfgWeapons", "MissileLauncher")
                .Class("ACE_Hellfire_AGM114K_drone", "CfgAmmo", "shotMissile")
                .At(1)
                .Shot("2:1", 1, "ace_hellfire_launcher_drone", "PylonRack", "ACE_Hellfire_AGM114K_drone", Origin)
                .Hit(1, "5:1", impact, "otochlaven")
                .Hit(1, "5:1", impact, "otochlaven")
                .Hit(1, "5:1", impact, "otocvez")
                .Row(4, "5:1", "7:1", "2:1")
        );

        var stats = result.Players["P1"];
        stats.ExplosiveHits.Should().Be(2);
        stats.TotalHits.Should().Be(2);
        stats.HitsByTargetType["vehicle"].Should().Be(2);
        stats.WeaponBreakdown["ace_hellfire_launcher_drone"].Hits.Should().Be(2);
        stats.KillsByWeapon["ace_hellfire_launcher_drone"].Count.Should().Be(1);
        stats.KillsByWeapon["ace_hellfire_launcher_drone"].Ammo["ACE_Hellfire_AGM114K_drone"].Should().Be(1);
        result.Mission.VehiclesDestroyed.Should().Be(1);
    }
}
