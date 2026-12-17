using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryControlFixTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void A_turret_seat_selects_the_gunner_control_when_the_driver_is_also_connected()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("14:1", "B_Soldier_F", "WEST", "Gunner", "P2")
                              .Row(9, "7:1", "6:1", "turret", new[] { "0" })
                              .Row(28, "2:1", "6:1", 2)
                              .Row(28, "14:1", "6:1", 3)
                              .At(5)
                              .Row(4, "3:1", "6:1", "7:1")
        );

        result.Players["P2"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["uavOperator"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void A_uav_start_does_not_close_an_open_zeus_interval()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Row(28, "2:1", "8:1", 1)
                              .Row(28, "2:1", "6:1", 2)
                              .At(1)
                              .Identity("8:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                              .Shot("8:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "head")
                              .Row(5, "3:1", "8:1", "8:1", "bullet", "Head", 1)
                              .Row(4, "3:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["zeusRemoteControl"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void A_uav_stop_does_not_close_an_open_zeus_interval()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Row(28, "2:1", "8:1", 1)
                              .Row(28, "2:1", "6:1", 0)
                              .At(1)
                              .Identity("8:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                              .Shot("8:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "head")
                              .Row(5, "3:1", "8:1", "8:1", "bullet", "Head", 1)
                              .Row(4, "3:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["zeusRemoteControl"] = 1, ["armedUnverified"] = 1 });
    }

    [Fact]
    public void A_zeus_start_does_not_close_an_open_uav_interval()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifleman")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(28, "2:1", "6:1", 2)
                              .Row(28, "2:1", "8:1", 1)
                              .At(5)
                              .Row(4, "3:1", "6:1", "7:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        result.Mission.KillsByMethod.Should().Equal(new Dictionary<string, int> { ["uavOperator"] = 1, ["armedUnverified"] = 1 });
    }
}
