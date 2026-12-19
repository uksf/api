using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryKillFixTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void A_tied_client_impact_credits_the_launch_controller_and_a_later_impact_does_not()
    {
        var server = new SegmentWriter("run", 1).At(0)
                                                .Identity("3:1", "O_Soldier_F", "EAST", "Enemy")
                                                .Identity("6:1", "B_UAV_02_dynamicLoadout_F", "WEST")
                                                .At(4)
                                                .Row(4, "3:1", "6:1", "6:1");
        var client = new SegmentWriter("run", 3, offsetMs: -1_000).At(0)
                                                                  .Identity("2:1", "B_Soldier_F", "WEST", "Alpha", "P1")
                                                                  .Identity("12:1", "B_Soldier_F", "WEST", "Relief", "P2")
                                                                  .Identity("7:1", "B_UAV_AI", "WEST")
                                                                  .Row(9, "7:1", "6:1", "turret", new[] { "0" })
                                                                  .At(2)
                                                                  .Row(10, "7:1")
                                                                  .At(5)
                                                                  .Shot("7:1", 1, "missiles_SCALPEL", "6Rnd_LG_scalpel", "M_Scalpel_AT", Origin, "2:1", "6:1")
                                                                  .Hit(1, "3:1", Target, "spine3")
                                                                  .At(6)
                                                                  .Shot("7:1", 2, "launch_RPG32_F", "RPG32_F", "R_PG32V_F", Origin, "12:1", "6:1")
                                                                  .Hit(2, "3:1", Target, "spine3");

        var result = TelemetryStatistics.Build([server.Rows().Concat(client.Rows())]);

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
        result.Players["P1"].KillsByWeapon["missiles_SCALPEL"].Ammo.Should().Equal(new Dictionary<string, int> { ["M_Scalpel_AT"] = 1 });
        result.Players["P2"].TotalShots.Should().Be(1);
        result.Players["P2"].Kills.Should().BeEquivalentTo(new KillStats());
        result.Players["P2"].KillsByWeapon.Should().BeEmpty();
    }

    [Fact]
    public void A_client_identity_credits_a_server_death()
    {
        var client = new SegmentWriter("run", 3).At(0).Identity("2:29", "B_Soldier_F", "WEST", "uksflifecycle", "P1");
        var server = new SegmentWriter("run", 1).At(0)
                                                .Identity("2:214", "O_Soldier_AR_F", "EAST", "Enemy")
                                                .At(1)
                                                .Identity("2:29", "B_Soldier_F", "WEST", "uksflifecycle", "")
                                                .Row(4, "2:214", "", "2:29", "2:29");
        var result = TelemetryStatistics.Build([client.Rows().Concat(server.Rows())]);

        result.Players["P1"].Kills.Direct.Should().Be(1);
        result.Mission.CasualtiesBySide["EAST"].Killed.Should().Be(1);
    }

    [Fact]
    public void An_identity_from_another_unit_is_not_borrowed()
    {
        var client = new SegmentWriter("run", 3).At(0).Identity("9:1", "B_Soldier_F", "WEST", "Other", "P1");
        var server = new SegmentWriter("run", 1).At(0)
                                                .Identity("2:214", "O_Soldier_AR_F", "EAST", "Enemy")
                                                .At(1)
                                                .Identity("2:29", "B_Soldier_F", "WEST", "uksflifecycle", "")
                                                .Row(4, "2:214", "", "2:29", "2:29");
        var result = TelemetryStatistics.Build([client.Rows().Concat(server.Rows())]);

        result.Players.Should().NotContainKey("P1");
    }
}
