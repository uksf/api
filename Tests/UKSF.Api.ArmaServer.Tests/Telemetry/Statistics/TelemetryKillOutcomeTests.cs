using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryKillOutcomeTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void Seated_friendly_fire_is_friendly_fire_and_not_a_vehicle_crew_kill()
    {
        var result = Build(
            Base()
                .Identity("4:1", "B_Soldier_F", "WEST", "Friend")
                .Identity("5:1", "B_MRAP_01_hmg_F", "WEST")
                .Row(9, "2:1", "5:1", "turret", new[] { "0" })
                .At(1)
                .Row(4, "4:1", "5:1", "2:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { FriendlyFire = 1 });
        result.Mission.KillsByMethod.GetValueOrDefault("vehicleCrew").Should().Be(0);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["friendlyFire"] = 1 });
    }

    [Fact]
    public void Uav_operator_civilian_kill_is_a_civilian_and_not_a_uav_operator_kill()
    {
        var result = Build(
            Base()
                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                .Identity("7:1", "B_UAV_AI", "WEST")
                .Identity("11:1", "C_man_1", "CIV", "Farmer")
                .Row(9, "7:1", "6:1", "turret", new[] { "0" })
                .At(1)
                .Shot("7:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin, "2:1")
                .Hit(1, "11:1", Target, "spine3")
                .Row(4, "11:1", "6:1", "7:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Civilians = 1 });
        result.Mission.KillsByMethod.GetValueOrDefault("uavOperator").Should().Be(0);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["civilians"] = 1 });
    }

    [Fact]
    public void Captive_friendly_is_a_captive_and_not_friendly_fire()
    {
        var result = Build(Base().Identity("4:1", "B_Soldier_F", "WEST", "Friend", "", 1).At(1).Row(4, "4:1", "2:1", "2:1"));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Captives = 1 });
        result.Mission.KillsByMethod.GetValueOrDefault("friendlyFire").Should().Be(0);
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["captives"] = 1 });
    }

    [Fact]
    public void Unconscious_respawn_after_the_assist_window_credits_the_enemy_wounder()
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
                .At(400)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats { Indirect = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void Unconscious_respawn_after_the_assist_window_with_a_friendly_wounder_credits_nobody()
    {
        var result = Build(
            Base()
                .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                .At(1)
                .Row(5, "12:1", "2:1", "2:1", "bullet", "Body", 0.5)
                .At(2)
                .Row(7, "12:1", 1)
                .At(400)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Players.Should().NotContainKey("E1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["scripted"] = 1 });
    }
}
