using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryWoundHitMatchTests
{
    private static readonly double[] Origin = [0, 0, 0];
    private static readonly double[] Target = [30, 40, 1];

    [Fact]
    public void Killing_wound_uses_its_one_hit_for_killer_and_weapon()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                              .Class("hgun_P07_F", "CfgWeapons", "Handgun")
                              .Class("B_9x21_Ball", "CfgAmmo", "shotBullet")
                              .At(1)
                              .Shot("12:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "head")
                              .Row(5, "3:1", "12:1", "12:1", "bullet", "Head", 1)
                              .At(2)
                              .Shot("2:1", 2, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin)
                              .Hit(2, "3:1", Target, "body")
                              .At(3)
                              .Row(4, "3:1", "2:1", "2:1")
        );

        result.Players["P2"].Kills.Direct.Should().Be(1);
        result.Players["P2"].KillsByWeapon.Keys.Should().Equal("arifle_MX_F");
        result.Players["P1"].Kills.Direct.Should().Be(0);
        result.Players["P1"].KillsByWeapon.Should().BeEmpty();
        result.Mission.KillsByMethod["direct"].Should().Be(1);
        result.Mission.KillsByMethod.Should().NotContainKey("collision");
    }

    [Fact]
    public void A_hit_matched_to_an_earlier_wound_is_not_reused_for_the_killing_wound()
    {
        var result = TelemetryKillTests.Build(
            TelemetryKillTests.Base()
                              .Identity("12:1", "B_Soldier_F", "WEST", "Two", "P2")
                              .Class("hgun_P07_F", "CfgWeapons", "Handgun")
                              .Class("B_9x21_Ball", "CfgAmmo", "shotBullet")
                              .At(1)
                              .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                              .Hit(1, "3:1", Target, "head")
                              .Row(5, "3:1", "2:1", "2:1", "bullet", "Head", 0.4)
                              .At(2)
                              .Shot("12:1", 2, "hgun_P07_F", "16Rnd_9x21_Mag", "B_9x21_Ball", Origin)
                              .Hit(2, "3:1", Target, "body")
                              .Row(5, "3:1", "12:1", "12:1", "bullet", "Body", 1)
                              .At(3)
                              .Row(4, "3:1", "2:1", "2:1")
        );

        result.Players["P2"].Kills.Direct.Should().Be(1);
        result.Players["P2"].KillsByWeapon.Keys.Should().Equal("hgun_P07_F");
        result.Players["P1"].Kills.Direct.Should().Be(0);
        result.Mission.KillsByMethod.Should().NotContainKey("collision");
    }
}
