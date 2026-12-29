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

    [Theory]
    [InlineData(693, 0, "ace_hellfire_launcher_drone")]
    [InlineData(906, 0, "arifle_MX_F")]
    [InlineData(945, 40, "ace_hellfire_launcher_drone")]
    [InlineData(946, 40, "arifle_MX_F")]
    public void A_client_impact_stamped_just_after_the_server_death_names_the_weapon(int impactMs, int clientRtt, string weapon)
    {
        var server = new SegmentWriter("run", 1).At(0)
                                                .Identity("2:222", "O_MBT_02_cannon_F", "EAST")
                                                .Class("O_MBT_02_cannon_F", "CfgVehicles", "1200")
                                                .Identity("2:223", "O_crew_F", "EAST")
                                                .Row(9, "2:223", "2:222", "driver", new[] { "-1" })
                                                .Identity("2:214", "uksf_air_reaper_raf", "WEST")
                                                .At(14, 655)
                                                .Row(4, "2:222", "2:214", "2:200", "", "");
        var client = new SegmentWriter("run", 3, rtt: clientRtt).At(0)
                                                                .Identity("2:200", "B_Soldier_F", "WEST", "Alpha", "P1")
                                                                .At(5)
                                                                .Shot("2:200", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                                                                .Hit(1, "2:222", Target)
                                                                .At(14, 646)
                                                                .Shot(
                                                                    "2:200",
                                                                    2,
                                                                    "ace_hellfire_launcher_drone",
                                                                    "PylonRack_2Rnd",
                                                                    "ACE_Hellfire_AGM114K_drone",
                                                                    Origin
                                                                )
                                                                .At(14, impactMs)
                                                                .Hit(2, "2:222", Target);

        var result = TelemetryStatistics.Build([server.Rows().Concat(client.Rows())]);

        result.Players["P1"].Kills.Should().BeEquivalentTo(new KillStats { Direct = 1 });
        result.Players["P1"].KillsByWeapon.Keys.Should().Equal(weapon);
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
