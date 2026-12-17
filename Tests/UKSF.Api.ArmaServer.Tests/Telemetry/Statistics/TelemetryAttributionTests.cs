using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryAttributionTests
{
    [Fact]
    public void Zeus_controlled_friendly_is_friendly_fire_and_not_a_zeus_kill()
    {
        var result = Build(
            Base()
                .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                .Identity("4:1", "B_Soldier_F", "WEST", "Friend")
                .Row(28, "2:1", "8:1", 1)
                .At(1)
                .Row(4, "4:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["friendlyFire"] = 1 });
    }

    [Fact]
    public void Zeus_controlled_civilian_is_a_civilian_and_not_a_zeus_kill()
    {
        var result = Build(
            Base()
                .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                .Identity("11:1", "C_man_1", "CIV", "Farmer")
                .Row(28, "2:1", "8:1", 1)
                .At(1)
                .Row(4, "11:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["civilians"] = 1 });
    }

    [Fact]
    public void Zeus_controlled_captive_is_a_captive_and_not_a_zeus_kill()
    {
        var result = Build(
            Base()
                .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                .Identity("10:1", "O_Soldier_F", "EAST", "Prisoner", "", 1)
                .Row(28, "2:1", "8:1", 1)
                .At(1)
                .Row(4, "10:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["captives"] = 1 });
    }

    [Fact]
    public void Civilian_attacker_killing_a_civilian_is_a_civilian_and_not_friendly_fire()
    {
        var result = Build(
            new SegmentWriter().At(0)
                               .Identity("11:1", "C_man_1", "CIV", "Farmer", "C1")
                               .Identity("11:2", "C_man_1", "CIV", "Other")
                               .At(1)
                               .Row(4, "11:2", "11:1", "11:1")
        );

        result.Players["C1"].Kills.Should().BeEquivalentTo(new KillStats { Civilians = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["civilians"] = 1 });
    }

    [Fact]
    public void Hostile_zeus_controlled_kill_stays_zeus_remote_control()
    {
        var result = Build(Base().Identity("8:1", "B_Soldier_F", "WEST", "Rifleman").Row(28, "2:1", "8:1", 1).At(1).Row(4, "3:1", "8:1", "8:1"));

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["zeusRemoteControl"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void Collision_stays_collision()
    {
        var result = Build(Base().Identity("5:1", "B_MRAP_01_F", "WEST").Row(9, "2:1", "5:1", "driver", new[] { "-1" }).At(3).Row(4, "3:1", "5:1", ""));

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Collisions = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["collision"] = 1 });
    }

    [Fact]
    public void Clear_then_respawn_is_scripted()
    {
        var result = Respawn(
            Base()
                .At(1)
                .Row(5, "12:1", "13:1", "13:1", "bullet", "LeftLeg", 0.5)
                .At(2)
                .Row(7, "12:1", 1)
                .At(3)
                .Row(7, "12:1", 0)
                .At(4)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["scripted"] = 1 });
    }

    [Fact]
    public void Second_unconscious_episode_with_no_new_wound_is_scripted()
    {
        var result = Respawn(
            Base()
                .At(1)
                .Row(5, "12:1", "13:1", "13:1", "bullet", "LeftLeg", 0.5)
                .At(2)
                .Row(7, "12:1", 1)
                .At(3)
                .Row(7, "12:1", 0)
                .At(399)
                .Row(7, "12:1", 1)
                .At(400)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["scripted"] = 1 });
    }

    [Fact]
    public void Second_unconscious_episode_credits_the_new_wounder()
    {
        var result = Respawn(
            Base()
                .Identity("14:1", "O_Soldier_F", "EAST", "Blue", "E2")
                .At(1)
                .Row(5, "12:1", "13:1", "13:1", "bullet", "LeftLeg", 0.5)
                .At(2)
                .Row(7, "12:1", 1)
                .At(3)
                .Row(7, "12:1", 0)
                .At(100)
                .Row(5, "12:1", "14:1", "14:1", "bullet", "Body", 0.4)
                .At(101)
                .Row(7, "12:1", 1)
                .At(400)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Players["E2"].Kills.Should().BeEquivalentTo(new KillStats { Indirect = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["direct"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void Later_friendly_wound_while_down_is_scripted_and_credits_neither_wounder()
    {
        var result = Respawn(
            Base()
                .At(1)
                .Row(5, "12:1", "13:1", "13:1", "bullet", "LeftLeg", 0.5)
                .At(2)
                .Row(7, "12:1", 1)
                .At(50)
                .Row(5, "12:1", "2:1", "2:1", "bullet", "Body", 0.2)
                .At(400)
                .Row(4, "12:1", "12:1", "")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Players["E1"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["scripted"] = 1 });
    }

    private static TelemetryStatisticsResult Respawn(SegmentWriter writer) =>
        Build(writer.Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2").Pose("12:1", 0, 0, 0).Identity("13:1", "O_Soldier_F", "EAST", "Red", "E1"));
}
