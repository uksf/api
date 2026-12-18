using System.IO;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryRecordedKillTests
{
    [Fact]
    public void Recorded_rifle_rows_credit_the_matched_hit_and_not_the_civilian()
    {
        var rows = TelemetryRows.Parse(new StringReader(File.ReadAllText("TestData/parity-kill-rows.txt"))).ToList();
        var result = TelemetryStatistics.Build([rows]);
        var stats = result.Players["76561198041153310"];

        stats.Kills.Direct.Should().Be(2);
        stats.Kills.Civilians.Should().Be(1);
        stats.Kills.Collisions.Should().Be(0);
        stats.KillsByWeapon["arifle_MX_ACO_pointer_F"].Count.Should().Be(2);
        stats.KillsByWeapon["arifle_MX_ACO_pointer_F"].Ammo["B_65x39_Caseless"].Should().Be(2);
        stats.KillsByWeapon.Should().NotContainKey("arifle_Katiba_ACO_pointer_F");
        stats.KillsByTargetType["infantry"].Count.Should().Be(2);
        stats.KillsByTargetType["infantry"].Types["O_Soldier_F"].Should().Be(2);
        stats.KillsByTargetType["infantry"].Types.Should().NotContainKey("C_man_1");
        result.Mission.VehiclesDestroyed.Should().Be(1);
        result.Mission.KillsByMethod["direct"].Should().Be(2);
        result.Mission.KillsByMethod["civilians"].Should().Be(1);
        result.Mission.KillsByMethod["collision"].Should().Be(1);
    }
}
