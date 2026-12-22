using System.Collections.Generic;
using System.IO;
using System.Linq;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Telemetry.Statistics;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryRecordedKillTests
{
    private static TelemetryStatisticsResult Build(string file) =>
        TelemetryStatistics.Build([TelemetryRows.Parse(new StringReader(File.ReadAllText(file))).ToList()]);

    [Fact]
    public void Recorded_rifle_rows_credit_every_engine_instigated_death_like_legacy()
    {
        var result = Build("TestData/parity-kill-rows.txt");
        var stats = result.Players["76561198041153310"];

        stats.Kills.Should().BeEquivalentTo(new KillStats { Direct = 3 });
        stats.KillsByTargetType["infantry"].Count.Should().Be(3);
        stats.KillsByTargetType["infantry"].Types.Should().Equal(new Dictionary<string, int> { ["O_Soldier_F"] = 2, ["C_man_1"] = 1 });
        result.Mission.VehiclesDestroyed.Should().Be(0);
    }

    [Fact]
    public void Recorded_mission_rows_keep_the_hellfire_on_the_tank_kill_and_count_each_missile_once()
    {
        var result = Build("TestData/parity-mission-rows.txt");
        var stats = result.Players["76561198041153310"];

        stats.Kills.Should().BeEquivalentTo(new KillStats { Direct = 4 });
        stats.KillsByTargetType["infantry"].Types.Should().Equal(new Dictionary<string, int> { ["O_Soldier_F"] = 2, ["C_man_1"] = 1 });
        stats.KillsByTargetType["vehicle"].Types.Should().Equal(new Dictionary<string, int> { ["O_MBT_02_cannon_F"] = 1 });
        stats.KillsByWeapon["arifle_MX_ACO_pointer_F"].Ammo.Should().Equal(new Dictionary<string, int> { ["B_65x39_Caseless"] = 3 });
        stats.KillsByWeapon["ace_hellfire_launcher_drone"].Ammo.Should().Equal(new Dictionary<string, int> { ["ACE_Hellfire_AGM114K_drone"] = 1 });
        stats.KillsByWeaponType.Should().Equal(new Dictionary<string, int> { ["AssaultRifle"] = 3, ["MissileLauncher"] = 1 });
        stats.ExplosiveHits.Should().Be(2);
        stats.HitsByTargetType["vehicle"].Should().Be(2);
        stats.TotalHits.Should().Be(14);
        result.Mission.VehiclesDestroyed.Should().Be(1);
    }
}
