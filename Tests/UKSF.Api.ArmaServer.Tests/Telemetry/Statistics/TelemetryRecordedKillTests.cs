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
    private const string RecordedTank = "R\t14\t2:261\tO_MBT_02_cannon_F\t";
    private const string TankDriver = "R\t14\t2:900\tO_crew_F\tEAST\nR\t9\t2:900\t2:261\tdriver\n";

    private static TelemetryStatisticsResult Build(string file) => BuildText(File.ReadAllText(file));

    private static TelemetryStatisticsResult BuildText(string text) => TelemetryStatistics.Build([TelemetryRows.Parse(new StringReader(text)).ToList()]);

    [Fact]
    public void Recorded_rifle_rows_count_the_civilian_apart_from_the_enemy_kills()
    {
        var result = Build("TestData/parity-kill-rows.txt");
        var stats = result.Players["76561198041153310"];

        stats.Kills.Should().BeEquivalentTo(new KillStats { Direct = 2, Civilians = 1 });
        stats.KillsByTargetType["infantry"].Count.Should().Be(2);
        stats.KillsByTargetType["infantry"].Types.Should().Equal(new Dictionary<string, int> { ["O_Soldier_F"] = 2 });
        result.Mission.VehiclesDestroyed.Should().Be(0);
    }

    [Fact]
    public void Recorded_mission_rows_count_the_tank_nobody_crewed_as_an_empty_vehicle()
    {
        var result = Build("TestData/parity-mission-rows.txt");
        var stats = result.Players["76561198041153310"];

        stats.Kills.Should()
        .BeEquivalentTo(
            new KillStats
            {
                Direct = 2,
                Civilians = 1,
                EmptyVehicles = 1
            }
        );
        stats.KillsByTargetType.Keys.Should().Equal("infantry");
        result.Mission.VehiclesDestroyed.Should().Be(1);
    }

    [Fact]
    public void Recorded_mission_rows_keep_the_hellfire_on_a_crewed_tank_and_count_each_missile_once()
    {
        var result = BuildText(File.ReadAllText("TestData/parity-mission-rows.txt").Replace(RecordedTank, TankDriver + RecordedTank));
        var stats = result.Players["76561198041153310"];

        stats.Kills.Should().BeEquivalentTo(new KillStats { Direct = 3, Civilians = 1 });
        stats.KillsByTargetType["infantry"].Types.Should().Equal(new Dictionary<string, int> { ["O_Soldier_F"] = 2 });
        stats.KillsByTargetType["vehicle"].Types.Should().Equal(new Dictionary<string, int> { ["O_MBT_02_cannon_F"] = 1 });
        stats.KillsByWeapon["arifle_MX_ACO_pointer_F"].Ammo.Should().Equal(new Dictionary<string, int> { ["B_65x39_Caseless"] = 2 });
        stats.KillsByWeapon["ace_hellfire_launcher_drone"].Ammo.Should().Equal(new Dictionary<string, int> { ["ACE_Hellfire_AGM114K_drone"] = 1 });
        stats.KillsByWeaponType.Should().Equal(new Dictionary<string, int> { ["AssaultRifle"] = 2, ["MissileLauncher"] = 1 });
        stats.ExplosiveHits.Should().Be(2);
        stats.HitsByTargetType["vehicle"].Should().Be(2);
        stats.TotalHits.Should().Be(14);
        result.Mission.VehiclesDestroyed.Should().Be(1);
    }
}
