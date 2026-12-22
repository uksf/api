using System.Collections.Generic;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using Xunit;
using static UKSF.Api.ArmaServer.Tests.Telemetry.Statistics.TelemetryKillTests;

namespace UKSF.Api.ArmaServer.Tests.Telemetry.Statistics;

public class TelemetryCombatTests
{
    private static readonly double[] Origin = [0, 0, 0];

    [Theory]
    [InlineData("2:1", "4:1", 5)]
    [InlineData("4:1", "2:1", 0)]
    public void Turret_shots_count_for_a_player_gunner_and_not_for_a_player_pilot(string gunner, string pilot, int expected)
    {
        var writer = Base()
                     .Identity("4:1", "B_Helipilot_F", "WEST")
                     .Identity("5:1", "uksf_air_apache_aac", "WEST")
                     .Row(9, pilot, "5:1", "driver", new[] { "-1" })
                     .Row(9, gunner, "5:1", "turret", new[] { "0" })
                     .At(1);
        for (var shot = 1; shot <= 5; shot++) writer.Shot(gunner, shot, "uksf_air_apache_m230", "uksf_air_apache_m230_mag", "B_30mm_HE", Origin);

        var result = Build(writer);

        var shots = result.Players.TryGetValue("P1", out var stats) ? stats.TotalShots : 0;
        shots.Should().Be(expected);
    }

    [Fact]
    public void Shots_and_hits_are_counted_per_weapon_and_ammo_with_engagement_distance()
    {
        var result = Build(
            Base()
                .Identity("5:1", "O_APC_Tracked_02_cannon_F", "EAST")
                .Class("O_APC_Tracked_02_cannon_F", "CfgVehicles", "550")
                .Class("R_PG32V_F", "CfgAmmo", "shotRocket")
                .At(1)
                .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Shot("2:1", 2, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Shot("2:1", 3, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                .Hit(1, "3:1", [30, 40, 0], "spine3")
                .Hit(3, "3:1", [60, 80, 0], "spine3")
                .Shot("2:1", 4, "launch_RPG32_F", "RPG32_F", "R_PG32V_F", Origin)
                .Row(3, 4, "5:1", 120, 160, 0, new[] { "hull" })
                .Hit(2, "", [5, 5, 0])
        );

        var stats = result.Players["P1"];
        stats.TotalShots.Should().Be(4);
        stats.TotalHits.Should().Be(3);
        stats.BallisticShots.Should().Be(3);
        stats.BallisticHits.Should().Be(2);
        stats.ExplosiveShots.Should().Be(1);
        stats.ExplosiveHits.Should().Be(1);
        stats.HitsByTargetType.Should().Equal(new Dictionary<string, int> { ["infantry"] = 2, ["vehicle"] = 1 });
        var rifle = stats.WeaponBreakdown["arifle_MX_F"];
        rifle.Shots.Should().Be(3);
        rifle.Hits.Should().Be(2);
        rifle.EngagementDistanceSum.Should().Be(150);
        rifle.MinEngagementDistance.Should().Be(50);
        rifle.MaxEngagementDistance.Should().Be(100);
        rifle.AmmoBreakdown["B_65x39_Caseless"].Shots.Should().Be(3);
        stats.WeaponBreakdown["launch_RPG32_F"]
        .Should()
        .BeEquivalentTo(
            new WeaponStats
            {
                Shots = 1,
                Hits = 1,
                EngagementDistanceSum = 200,
                MinEngagementDistance = 200,
                MaxEngagementDistance = 200,
                AmmoBreakdown = new Dictionary<string, AmmoStats>
                {
                    ["R_PG32V_F"] = new()
                    {
                        Shots = 1,
                        Hits = 1,
                        EngagementDistanceSum = 200,
                        MinEngagementDistance = 200,
                        MaxEngagementDistance = 200
                    }
                }
            }
        );
    }

    [Fact]
    public void Unhit_weapon_normalizes_min_engagement_distance_to_zero()
    {
        var result = Build(Base().At(1).Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin));

        var weapon = result.Players["P1"].WeaponBreakdown["arifle_MX_F"];
        weapon.MinEngagementDistance.Should().Be(0);
        weapon.AmmoBreakdown["B_65x39_Caseless"].MinEngagementDistance.Should().Be(0);
    }

    [Fact]
    public void Summing_unhit_and_hit_runs_keeps_the_hit_min_engagement_distance()
    {
        var unhit = Base().At(1).Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin).Rows();
        var hit = Base()
                  .At(1)
                  .Shot("2:1", 1, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin)
                  .Hit(1, "3:1", [60, 80, 0], "spine3")
                  .Rows();

        var result = UKSF.Api.ArmaServer.Telemetry.Statistics.TelemetryStatistics.Build([unhit, hit]);

        var weapon = result.Players["P1"].WeaponBreakdown["arifle_MX_F"];
        weapon.MinEngagementDistance.Should().Be(100);
        weapon.AmmoBreakdown["B_65x39_Caseless"].MinEngagementDistance.Should().Be(100);
    }

    [Fact]
    public void Infantry_hits_are_classified_by_body_part()
    {
        var writer = Base().At(1);
        string[][] selections = [["head", "neck"], ["leftleg"], ["hand_r"], ["spine3"], ["pelvis", "leftfoot"]];
        for (var seq = 1; seq <= selections.Length; seq++)
            writer.Shot("2:1", seq, "arifle_MX_F", "30Rnd_65x39_caseless_mag", "B_65x39_Caseless", Origin).Hit(seq, "3:1", [10, 0, 0], selections[seq - 1]);

        var stats = Build(writer).Players["P1"];

        stats.BodyPartHits.Should()
        .Equal(
            new Dictionary<string, int>
            {
                ["head"] = 1,
                ["legs"] = 2,
                ["arms"] = 1,
                ["torso"] = 1
            }
        );
        stats.WeaponBreakdown["arifle_MX_F"].AmmoBreakdown["B_65x39_Caseless"].BodyPartHits.Should().Equal(stats.BodyPartHits);
    }

    [Fact]
    public void Distance_is_split_between_foot_path_and_the_vehicle_path_while_seated()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_MRAP_01_F", "WEST")
                .Pose("2:1", 0, 0, 0)
                .At(1)
                .Pose("2:1", 3, 4, 0)
                .At(2)
                .Pose("2:1", 3, 4, 12)
                .At(3)
                .Pose("2:1", 503, 4, 12)
                .At(10)
                .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                .At(11)
                .VehiclePose("5:1", 0, 0, 0)
                .At(12)
                .VehiclePose("5:1", 60, 80, 0)
                .At(14)
                .Row(10, "2:1")
                .At(15)
                .VehiclePose("5:1", 600, 800, 0)
                .Pose("2:1", 65, 80, 0)
                .At(16)
                .Pose("2:1", 65, 90, 0)
        );

        result.Players["P1"].DistanceOnFoot.Should().Be(27);
        result.Players["P1"].DistanceInVehicle.Should().Be(100);
    }

    [Fact]
    public void Fuel_used_counts_every_drop_and_ignores_a_refuel()
    {
        var result = Build(
            Base()
                .Identity("5:1", "B_MRAP_01_F", "WEST")
                .Class("B_MRAP_01_F", "CfgVehicles", "100")
                .Row(9, "2:1", "5:1", "driver", new[] { "-1" })
                .Row(33, "5:1", 1, 1, 0)
                .At(10)
                .Row(33, "5:1", 0.75, 1, 0)
                .At(20)
                .Row(33, "5:1", 1, 0, 0)
                .At(30)
                .Row(33, "5:1", 0.875, 1, 0)
        );

        result.Players["P1"].TotalFuelLitres.Should().Be(37.5);
    }

    [Fact]
    public void Medical_states_wounds_and_explosives_are_counted_for_the_player()
    {
        var result = Build(
            Base()
                .At(1)
                .Row(5, "2:1", "3:1", "3:1", "bullet", "#structural", 0.3, "LeftArm", 0.2, "Body", 0)
                .Row(7, "2:1", 1)
                .Row(8, "2:1", 1)
                .Row(15, "2:1", 1)
                .At(2)
                .Row(7, "2:1", 0)
                .Row(16, "2:1", "9:9", "DemoCharge_F", 90, 0, 1, 2, 3)
        );

        var stats = result.Players["P1"];
        stats.TimesWounded.Should().Be(1);
        stats.WoundsByBodyPart.Should().Equal(new Dictionary<string, int> { ["structural"] = 1, ["leftarm"] = 1 });
        stats.WoundsByDamageType.Should().Equal(new Dictionary<string, int> { ["bullet"] = 1 });
        stats.TimesUnconscious.Should().Be(1);
        stats.TimesInCardiacArrest.Should().Be(1);
        stats.TimesInComa.Should().Be(1);
        stats.ExplosivesPlaced.Should().Be(1);
        result.Mission.CasualtiesBySide["WEST"].Should().BeEquivalentTo(new CasualtyStats { Wounded = 1, Unconscious = 1 });
    }

    [Fact]
    public void Missing_producers_area_switches_and_a_missing_run_end_are_gap_records()
    {
        var result = Build(
            Base()
                .Row(26, 1, 2, "", "__SERVER__", "server")
                .Row(26, 3, 5, "76561198000000000", "Alpha", "client")
                .At(10)
                .Row(42, "medical", 0)
                .At(70)
                .Row(42, "medical", 1)
                .At(80)
                .Row(27, 3)
                .Row(42, "status", 0)
        );

        result.Mission.Gaps.Should()
        .BeEquivalentTo(
            new List<StatisticsGap>
            {
                new()
                {
                    Reason = "run-end-missing",
                    Producer = 1,
                    From = SegmentWriter.TimeOf(80)
                },
                new()
                {
                    Reason = "producer-missing",
                    Producer = 3,
                    From = SegmentWriter.TimeOf(0),
                    To = SegmentWriter.TimeOf(80)
                },
                new()
                {
                    Reason = "area-off",
                    Producer = 1,
                    Area = "medical",
                    From = SegmentWriter.TimeOf(10),
                    To = SegmentWriter.TimeOf(70)
                },
                new()
                {
                    Reason = "area-off",
                    Producer = 1,
                    Area = "status",
                    From = SegmentWriter.TimeOf(80)
                }
            }
        );
    }
}
