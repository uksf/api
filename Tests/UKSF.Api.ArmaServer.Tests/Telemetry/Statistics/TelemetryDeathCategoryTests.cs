using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryDeathCategoryTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    internal static SegmentWriter Squad() =>
        Base()
            .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
            .Identity("13:1", "O_Soldier_F", "EAST", "Red", "E1")
            .Identity("9:1", "B_Truck_01_transport_F", "WEST")
            .Class("B_Truck_01_transport_F", "CfgVehicles", "100");

    [Fact]
    public void A_friendly_shot_is_friendly_fire_with_no_weapon_kill_and_is_still_a_casualty()
    {
        var result = Build(
            Squad()
                .At(1)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "12:1", Target, "head")
                .Row(4, "12:1", "2:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { FriendlyFire = 1 });
        result.Players["P1"].KillsByTargetType.Should().BeEmpty();
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
        result.Players["P1"].KillsByWeaponType.Should().BeEmpty();
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Fact]
    public void An_independent_enemy_is_a_kill()
    {
        var result = Build(Base().Identity("4:1", "I_Soldier_F", "GUER", "Rebel").At(1).Row(4, "4:1", "2:1", "2:1"));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
    }

    [Fact]
    public void A_captive_teammate_is_a_captive_and_not_friendly_fire()
    {
        var result = Build(Base().Identity("4:1", "B_Soldier_F", "WEST", "Friend", "", 1).At(1).Row(4, "4:1", "2:1", "2:1"));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Captives = 1 });
    }

    [Fact]
    public void A_drone_strike_on_a_civilian_counts_against_the_operator()
    {
        var result = Build(
            Base()
                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                .Identity("7:1", "B_UAV_AI", "WEST")
                .Identity("11:1", "C_man_1", "CIV", "Farmer")
                .Row(9, "7:1", "6:1", "turret", new[] { "0" })
                .At(1)
                .Shot("7:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin, "2:1", "6:1")
                .Hit(1, "11:1", Target, "spine3")
                .Row(4, "11:1", "6:1", "7:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Civilians = 1 });
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
    }

    [Fact]
    public void A_player_who_kills_themselves_is_a_casualty_and_nobodys_kill()
    {
        var result = Build(Base().At(1).Row(4, "2:1", "2:1", "2:1"));

        result.Players.Should().NotContainKey("P1");
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Theory]
    [InlineData("3:1", "EAST")]
    [InlineData("12:1", "WEST")]
    public void Running_someone_over_is_a_collision_for_the_driver_on_either_side(string victim, string side)
    {
        var result = Build(
            Squad().Row(9, "2:1", "9:1", "driver", new[] { "-1" }).At(3).Row(5, victim, "9:1", "2:1", "collision", "Body", 1).Row(4, victim, "9:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
        result.Players["P1"].KillsByTargetType.Should().BeEmpty();
        result.Mission.CasualtiesBySide[side].Killed.Should().Be(1);
    }

    [Fact]
    public void A_victim_who_bleeds_out_a_minute_after_being_run_over_is_still_a_collision()
    {
        var result = Build(
            Squad().Row(9, "2:1", "9:1", "driver", new[] { "-1" }).At(3).Row(5, "3:1", "9:1", "2:1", "collision", "Body", 1).At(63).Row(4, "3:1", "9:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
    }

    [Fact]
    public void A_passenger_crash_counts_against_the_driver_and_not_the_enemy_who_shot_the_passenger_earlier()
    {
        var result = Build(
            Squad()
                .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                .Row(9, "12:1", "9:1", "cargo", new[] { "0" })
                .At(1)
                .Row(5, "12:1", "13:1", "13:1", "B_762x51_Ball", "Body", 0.3)
                .At(60)
                .Row(5, "12:1", "12:1", "", "vehiclecrash", "Body", 1)
                .Row(4, "12:1", "13:1", "13:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
    }

    [Fact]
    public void A_driver_who_dies_in_their_own_crash_is_a_casualty_and_nobodys_collision()
    {
        var result = Build(
            Squad().Row(9, "2:1", "9:1", "driver", new[] { "-1" }).At(3).Row(5, "2:1", "2:1", "", "vehiclecrash", "Body", 1).Row(4, "2:1", "2:1", "")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Theory]
    [InlineData(3, 1, 1)]
    [InlineData(12, 0, 1)]
    [InlineData(14, 0, 0)]
    public void A_driver_who_dies_or_leaves_up_to_ten_seconds_before_the_passenger_is_hurt_still_caused_the_crash(int second, int millisecond, int collisions)
    {
        var result = Build(
            Squad()
                .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                .Row(9, "12:1", "9:1", "cargo", new[] { "0" })
                .At(3)
                .Row(5, "2:1", "2:1", "", "vehiclecrash", "Body", 1)
                .Row(4, "2:1", "2:1", "")
                .At(second, millisecond)
                .Row(5, "12:1", "12:1", "", "vehiclecrash", "Body", 1)
                .Row(4, "12:1", "12:1", "")
        );

        (result.Players.GetValueOrDefault("P1")?.Kills.Collisions ?? 0).Should().Be(collisions);
    }

    [Theory]
    [InlineData("12:1", "")]
    [InlineData("13:1", "13:1")]
    public void A_passenger_who_bleeds_out_unconscious_long_after_the_crash_is_still_a_collision(string killer, string instigator)
    {
        var result = Build(
            Squad()
                .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                .Row(9, "12:1", "9:1", "cargo", new[] { "0" })
                .At(3)
                .Row(5, "12:1", "12:1", "", "vehiclecrash", "Body", 1)
                .Row(7, "12:1", 1)
                .At(90)
                .Row(4, "12:1", killer, instigator)
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Theory]
    [InlineData(13, 0, 1)]
    [InlineData(13, 1, 0)]
    public void A_conscious_passenger_has_ten_seconds_to_die_of_the_crash(int second, int millisecond, int collisions)
    {
        var result = Build(
            Squad()
                .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                .Row(9, "12:1", "9:1", "cargo", new[] { "0" })
                .At(3)
                .Row(5, "12:1", "12:1", "", "vehiclecrash", "Body", 1)
                .At(second, millisecond)
                .Row(4, "12:1", "12:1", "")
        );

        (result.Players.GetValueOrDefault("P1")?.Kills.Collisions ?? 0).Should().Be(collisions);
    }

    [Fact]
    public void Running_over_a_captive_is_a_collision_and_not_a_captive_kill()
    {
        var result = Build(
            Squad()
                .Identity("14:1", "O_Soldier_F", "EAST", "Prisoner", "", 1)
                .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                .At(3)
                .Row(5, "14:1", "9:1", "2:1", "collision", "Body", 1)
                .Row(4, "14:1", "9:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
    }

    [Fact]
    public void An_old_crash_wound_does_not_hide_a_later_enemy_kill()
    {
        var result = Build(
            Squad().Row(9, "3:1", "9:1", "cargo", new[] { "0" }).At(1).Row(5, "3:1", "3:1", "", "vehiclecrash", "Body", 0.2).At(120).Row(4, "3:1", "2:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
    }

    [Fact]
    public void An_unconscious_player_who_respawns_is_the_kill_of_the_enemy_who_wounded_them_last()
    {
        var result = Build(
            Squad()
                .At(1)
                .Row(5, "12:1", "2:1", "2:1", "B_65x39_Caseless", "Body", 0.2)
                .At(2)
                .Row(5, "12:1", "13:1", "13:1", "B_762x51_Ball", "Body", 0.5)
                .Row(7, "12:1", 1)
                .At(400)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats { Indirect = 1 });
        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Fact]
    public void An_unconscious_player_downed_by_ai_who_respawns_is_a_casualty()
    {
        var result = Build(Squad().At(1).Row(5, "12:1", "3:1", "3:1", "B_762x51_Ball", "Body", 0.5).Row(7, "12:1", 1).At(20).Row(4, "12:1", "12:1", ""));

        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(1);
    }

    [Fact]
    public void An_unconscious_player_whose_last_wound_was_friendly_is_nobodys_kill_on_respawn()
    {
        var result = Build(
            Squad()
                .At(1)
                .Row(5, "12:1", "13:1", "13:1", "B_762x51_Ball", "Body", 0.5)
                .Row(7, "12:1", 1)
                .At(2)
                .Row(5, "12:1", "2:1", "2:1", "B_65x39_Caseless", "Body", 0.2)
                .At(20)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_respawn_after_recovering_from_the_enemy_wound_is_nobodys_kill(bool downedAgain)
    {
        var writer = Squad().At(1).Row(5, "12:1", "13:1", "13:1", "B_762x51_Ball", "Body", 0.5).Row(7, "12:1", 1).At(5).Row(7, "12:1", 0);
        if (downedAgain) writer.At(10).Row(7, "12:1", 1);
        var result = Build(writer.At(20).Row(4, "12:1", "12:1", ""));

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.CasualtiesBySide["WEST"].Killed.Should().Be(0);
    }
}
