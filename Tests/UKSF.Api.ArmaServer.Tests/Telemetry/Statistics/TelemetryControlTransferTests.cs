using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryControlTransferTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void A_zeus_transfer_closes_the_previous_target_and_keeps_the_uav_channel()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifle", "A1")
                              .Identity("9:1", "B_Soldier_F", "WEST", "Rifle", "B1")
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("15:1", "O_Soldier_F", "EAST", "Two")
                              .Identity("16:1", "O_Soldier_F", "EAST", "Three")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(28, "2:1", "8:1", 1)
                              .Row(28, "2:1", "6:1", 2)
                              .At(1)
                              .Row(28, "2:1", "9:1", 1)
                              .At(3)
                              .Shot("8:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "head")
                              .Row(4, "3:1", "8:1", "8:1")
                              .Shot("9:1", 2, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(2, "15:1", Target, "head")
                              .Row(4, "15:1", "9:1", "9:1")
                              .At(5)
                              .Row(4, "16:1", "6:1", "7:1")
        );

        result.Players["A1"].Kills.Direct.Should().Be(1);
        result.Players.Should().NotContainKey("B1");
        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        result.Mission.KillsByMethod["zeusRemoteControl"].Should().Be(1);
        result.Mission.KillsByMethod["direct"].Should().Be(1);
        result.Mission.KillsByMethod["uavOperator"].Should().Be(1);
    }

    [Fact]
    public void A_uav_transfer_closes_the_previous_target_and_keeps_the_zeus_channel()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifle", "Z1")
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("16:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("17:1", "B_UAV_AI", "WEST")
                              .Identity("15:1", "O_Soldier_F", "EAST", "Two")
                              .Identity("18:1", "O_Soldier_F", "EAST", "Three")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(9, "17:1", "16:1", "driver", new[] { "-1" })
                              .Row(28, "2:1", "8:1", 1)
                              .Row(28, "2:1", "6:1", 2)
                              .At(1)
                              .Row(28, "2:1", "16:1", 2)
                              .At(5)
                              .Row(4, "3:1", "6:1", "7:1")
                              .Row(4, "15:1", "16:1", "17:1")
                              .Row(4, "18:1", "8:1", "8:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        result.Players.Should().NotContainKey("Z1");
        result.Mission.KillsByMethod["uavOperator"].Should().Be(1);
        result.Mission.KillsByMethod["zeusRemoteControl"].Should().Be(1);
    }

    [Fact]
    public void A_uav_role_change_closes_the_previous_role_on_the_same_target()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("18:1", "B_UAV_AI", "WEST")
                              .Identity("15:1", "O_Soldier_F", "EAST", "Two")
                              .Identity("16:1", "O_Soldier_F", "EAST", "Three")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(9, "18:1", "6:1", "turret", new[] { "0" })
                              .Row(28, "2:1", "6:1", 2)
                              .At(1)
                              .Row(4, "3:1", "6:1", "7:1")
                              .At(2)
                              .Row(28, "2:1", "6:1", 3)
                              .At(5)
                              .Row(4, "15:1", "6:1", "7:1")
                              .Row(4, "16:1", "6:1", "18:1")
        );

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 2, AsUavOperator = 2 });
    }

    [Fact]
    public void Releasing_zeus_while_a_uav_is_active_drops_only_the_zeus_channel()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifle", "A1")
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("15:1", "O_Soldier_F", "EAST", "Two")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(28, "2:1", "8:1", 1)
                              .Row(28, "2:1", "6:1", 2)
                              .At(1)
                              .Row(28, "2:1", "8:1", 0)
                              .At(3)
                              .Shot("8:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "head")
                              .Row(4, "3:1", "8:1", "8:1")
                              .Row(4, "15:1", "6:1", "7:1")
        );

        result.Players["A1"].Kills.Direct.Should().Be(1);
        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1, AsUavOperator = 1 });
        result.Mission.KillsByMethod.Should().NotContainKey("zeusRemoteControl");
    }

    [Fact]
    public void Releasing_a_uav_while_zeus_is_active_drops_only_the_uav_channel()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("8:1", "B_Soldier_F", "WEST", "Rifle", "Z1")
                              .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                              .Identity("7:1", "B_UAV_AI", "WEST")
                              .Identity("15:1", "O_Soldier_F", "EAST", "Two")
                              .Row(9, "7:1", "6:1", "driver", new[] { "-1" })
                              .Row(28, "2:1", "6:1", 2)
                              .Row(28, "2:1", "8:1", 1)
                              .At(1)
                              .Row(28, "2:1", "6:1", 0)
                              .At(5)
                              .Row(4, "3:1", "6:1", "7:1")
                              .Row(4, "15:1", "8:1", "8:1")
        );

        result.Players.Should().NotContainKey("P1");
        result.Players.Should().NotContainKey("Z1");
        result.Mission.KillsByMethod["zeusRemoteControl"].Should().Be(1);
        result.Mission.KillsByMethod.Should().NotContainKey("uavOperator");
    }
}
