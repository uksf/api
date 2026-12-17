using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryKillReviewTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void Open_control_interval_with_rtt_still_covers_a_later_shot()
    {
        var result = TelemetryKillTests.Build(
            new SegmentWriter(rtt: 50).At(0)
                                      .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                      .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                                      .Identity("3:1", "O_Soldier_F", "EAST", "Enemy")
                                      .Pose("3:1", 0, 0, 0)
                                      .Class("arifle_MX_F", "CfgWeapons", "AssaultRifle")
                                      .Class("B_65x39_Caseless", "CfgAmmo", "shotBullet")
                                      .Row(28, "2:1", "8:1", 1)
                                      .At(1)
                                      .Identity("8:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                      .Shot("8:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                                      .Hit(1, "3:1", Target, "head")
                                      .Row(4, "3:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["zeusRemoteControl"] = 1 });
    }

    [Fact]
    public void Zeus_who_releases_before_impact_is_still_credited_at_fire_time()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                              .Row(28, "2:1", "8:1", 1)
                              .At(1)
                              .Identity("8:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                              .Shot("8:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .At(2)
                              .Row(28, "2:1", "8:1", 0)
                              .At(5)
                              .Hit(1, "3:1", Target, "head")
                              .Row(4, "3:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["zeusRemoteControl"] = 1 });
    }

    [Fact]
    public void Non_shot_uav_ram_credits_the_driver_when_a_gunner_is_also_controlling()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("14:1", "B_Soldier_F", "WEST", "Gunner", "P2")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(28, "2:1", "6:1", 2)
                              .Row(28, "14:1", "6:1", 3)
                              .At(5)
                              .Row(4, "3:1", "6:1", "7:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        result.Players.Should().NotContainKey("P2");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["uavOperator"] = 1 });
    }

    [Fact]
    public void Overlapping_driver_controls_credit_nobody_and_are_ambiguous()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("14:1", "B_Soldier_F", "WEST", "Other", "P2")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(28, "2:1", "6:1", 2)
                              .Row(28, "14:1", "6:1", 2)
                              .At(5)
                              .Row(4, "3:1", "6:1", "7:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Players.Should().NotContainKey("P2");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["ambiguous"] = 1 });
    }

    [Fact]
    public void Clear_and_re_entry_in_the_same_millisecond_do_not_revive_the_old_wound()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                              .Identity("13:1", "O_Soldier_F", "EAST", "Red", "E1")
                              .At(1)
                              .Row(5, "12:1", "13:1", "13:1", "bullet", "Body", 0.5)
                              .At(2)
                              .Row(7, "12:1", 1)
                              .At(3)
                              .Row(7, "12:1", 0)
                              .Row(7, "12:1", 1)
                              .At(4)
                              .Row(4, "12:1", "12:1", "")
        );

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["scripted"] = 1 });
    }

    [Fact]
    public void Wound_after_the_clear_in_the_same_millisecond_is_the_new_episode()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                              .Pose("12:1", 0, 0, 0)
                              .Identity("13:1", "O_Soldier_F", "EAST", "Red", "E1")
                              .Identity("15:1", "O_Soldier_F", "EAST", "Blue", "E2")
                              .At(1)
                              .Row(5, "12:1", "13:1", "13:1", "bullet", "Body", 0.5)
                              .At(2)
                              .Row(7, "12:1", 1)
                              .At(3)
                              .Row(7, "12:1", 0)
                              .Row(5, "12:1", "15:1", "15:1", "bullet", "Body", 0.4)
                              .At(4)
                              .Row(7, "12:1", 1)
                              .At(5)
                              .Row(4, "12:1", "12:1", "")
        );

        result.Players["E2"].Kills.Indirect.Should().Be(1);
        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1 });
    }

    [Fact]
    public void Wound_recorded_after_the_death_at_the_same_timestamp_does_not_count()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                              .Pose("12:1", 0, 0, 0)
                              .Identity("13:1", "O_Soldier_F", "EAST", "Red", "E1")
                              .At(1)
                              .Row(5, "12:1", "13:1", "13:1", "bullet", "Body", 0.5)
                              .At(2)
                              .Row(7, "12:1", 1)
                              .At(10)
                              .Row(4, "12:1", "12:1", "")
                              .Row(5, "12:1", "2:1", "2:1", "bullet", "Body", 0.2)
        );

        result.Players["E1"].Kills.Indirect.Should().Be(1);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1 });
    }

    [Fact]
    public void Passenger_crash_credits_the_driver()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("9:1", "B_Truck_01_transport_F", "WEST")
                              .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                              .Row(9, "3:1", "9:1", "cargo", new[] { "-1" })
                              .At(4)
                              .Row(5, "3:1", "9:1", "", "vehiclecrash", "Body", 1)
                              .Row(4, "3:1", "", "")
        );

        result.Players["P1"].Kills.Collisions.Should().Be(1);
        result.Players["P1"].Kills.Direct.Should().Be(0);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["collision"] = 1 });
    }

    [Fact]
    public void Future_hit_does_not_block_a_passenger_crash()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("9:1", "B_Truck_01_transport_F", "WEST")
                              .Row(9, "2:1", "9:1", "driver", new[] { "-1" })
                              .Row(9, "3:1", "9:1", "cargo", new[] { "-1" })
                              .At(4)
                              .Row(5, "3:1", "9:1", "2:1", "vehiclecrash", "Body", 1)
                              .Row(4, "3:1", "9:1", "2:1")
                              .At(10)
                              .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "body")
        );

        result.Players["P1"].Kills.Collisions.Should().Be(1);
        result.Players["P1"].Kills.Direct.Should().Be(0);
    }

    [Fact]
    public void Occupant_who_dies_with_the_vehicle_is_the_destroyers_kill_and_a_later_or_dismounted_death_is_not()
    {
        var withVehicle = TelemetryKillTests.Build(
            ArmedEnemy()
                .Identity("9:1", "O_Truck_02_F", "EAST")
                .Row(9, "3:1", "9:1", "cargo", new[] { "-1" })
                .At(3)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "9:1", Target, "hull")
                .Row(4, "9:1", "2:1", "2:1")
                .Row(4, "3:1", "", "")
        );
        var dismounted = TelemetryKillTests.Build(
            ArmedEnemy()
                .Identity("9:1", "O_Truck_02_F", "EAST")
                .Row(9, "3:1", "9:1", "cargo", new[] { "-1" })
                .At(2)
                .Row(10, "3:1")
                .At(3)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "9:1", Target, "hull")
                .Row(4, "9:1", "2:1", "2:1")
                .Row(4, "3:1", "", "")
        );
        var outside = TelemetryKillTests.Build(
            ArmedEnemy()
                .Identity("9:1", "O_Truck_02_F", "EAST")
                .Row(9, "3:1", "9:1", "cargo", new[] { "-1" })
                .At(3)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "9:1", Target, "hull")
                .Row(4, "9:1", "2:1", "2:1")
                .At(8)
                .Row(4, "3:1", "", "")
        );

        withVehicle.Players["P1"].Kills.Direct.Should().Be(1);
        dismounted.Players["P1"].Kills.Direct.Should().Be(0);
        outside.Players["P1"].Kills.Direct.Should().Be(0);
    }

    [Fact]
    public void Headline_kills_require_a_confirmed_hostile_armed_non_captive_victim()
    {
        var armed = TelemetryKillTests.Build(ArmedEnemy().At(1).Row(4, "3:1", "2:1", "2:1"));
        var unarmed = TelemetryKillTests.Build(TelemetryKillTests.Base().At(0).UnarmedPose("3:1", 0, 0, 0).At(1).Row(4, "3:1", "2:1", "2:1"));
        var unknown = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("16:1", "O_Soldier_F", "UNKNOWN", "Unknown").Pose("16:1", 0, 0, 0).At(1).Row(4, "16:1", "2:1", "2:1")
        );
        var neutral = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("17:1", "I_Soldier_F", "GUER", "Independent").Pose("17:1", 0, 0, 0).At(1).Row(4, "17:1", "2:1", "2:1")
        );
        var captive = TelemetryKillTests.Build(
            TelemetryKillTests.Base().At(0).Identity("18:1", "C_man_1", "CIV", "Prisoner", "", 1).At(1).Row(4, "18:1", "2:1", "2:1")
        );

        armed.Players["P1"].Kills.Direct.Should().Be(1);
        armed.Mission.KillsByMethod["direct"].Should().Be(1);
        unarmed.Players.Should().NotContainKey("P1");
        unarmed.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["unarmed"] = 1 });
        unknown.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["missingEvidence"] = 1 });
        unknown.Players.Should().NotContainKey("P1");
        neutral.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["neutral"] = 1 });
        neutral.Players.Should().NotContainKey("P1");
        captive.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["captives"] = 1 });
        captive.Players["P1"].Kills.Captives.Should().Be(1);
        captive.Players["P1"].Kills.Direct.Should().Be(0);
    }

    private static SegmentWriter ArmedEnemy() => TelemetryKillTests.Base().At(0).Pose("3:1", 0, 0, 0);
}
