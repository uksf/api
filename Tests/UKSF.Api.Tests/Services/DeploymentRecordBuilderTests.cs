using System;
using FluentAssertions;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.Tests.Services;

public class DeploymentRecordBuilderTests
{
    private static DateTime Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    [Fact]
    public void Empty_history_has_zero_hours_and_unknown_accuracy()
    {
        var record = DeploymentRecordBuilder.Build("player", [], []);
        record.FieldHours.Should().Be(0);
        record.InField.AccuracyPercent.Should().BeNull();
    }

    [Fact]
    public void Missing_presence_makes_field_hours_unknown()
    {
        var record = DeploymentRecordBuilder.Build("player", [], [new MissionSession { FirstBatchReceived = Utc(1, 1, 0) }]);
        ((object)record.FieldHours).Should().BeNull();
    }

    [Fact]
    public void Missing_mission_end_and_last_batch_make_hours_unknown()
    {
        var session = new MissionSession
        {
            FirstBatchReceived = Utc(1, 1, 10),
            PlayerPresence =
            [
                new()
                {
                    Uid = "player",
                    Connected = Utc(1, 1, 10),
                    Disconnected = Utc(1, 1, 11)
                }
            ]
        };
        DeploymentRecordBuilder.Build("player", [new PlayerMissionStats()], [session]).FieldHours.Should().BeNull();
    }

    [Fact]
    public void Presence_is_clipped_and_overlaps_merged()
    {
        var session = new MissionSession
        {
            MissionStarted = Utc(1, 1, 10),
            MissionEnded = Utc(1, 1, 14),
            PlayerPresence =
            [
                new()
                {
                    Uid = "player",
                    Connected = Utc(1, 1, 9),
                    Disconnected = Utc(1, 1, 11)
                },
                new()
                {
                    Uid = "player",
                    Connected = Utc(1, 1, 10, 30),
                    Disconnected = Utc(1, 1, 12)
                },
                new()
                {
                    Uid = "player",
                    Connected = Utc(1, 1, 13),
                    Disconnected = Utc(1, 1, 15)
                }
            ]
        };
        DeploymentRecordBuilder.Build("player", [new PlayerMissionStats()], [session]).FieldHours.Should().Be(3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Open_presence_uses_mission_end_or_last_batch(bool missionEnded)
    {
        var session = new MissionSession
        {
            FirstBatchReceived = Utc(1, 1, 10),
            LastBatchReceived = Utc(1, 1, 12),
            MissionEnded = missionEnded ? Utc(1, 1, 13) : null,
            PlayerPresence = [new() { Uid = "player", Connected = Utc(1, 1, 11) }]
        };
        DeploymentRecordBuilder.Build("player", [new PlayerMissionStats()], [session]).FieldHours.Should().Be(missionEnded ? 2 : 1);
    }

    [Fact]
    public void Legacy_hits_cannot_establish_accuracy()
    {
        var record = DeploymentRecordBuilder.Build("player", [new PlayerMissionStats { BallisticShots = 100, BallisticHits = 30 }], []);
        record.InField.AccuracyPercent.Should().BeNull();
    }

    [Fact]
    public void Attendance_uses_london_dates_and_deduplicates_across_utc_midnight()
    {
        MissionSession[] sessions =
        [
            new() { FirstBatchReceived = Utc(3, 29, 23, 30) },
            new() { FirstBatchReceived = Utc(3, 30, 0, 30) },
            new() { FirstBatchReceived = Utc(11, 1, 23, 30) }
        ];
        var attendance = DeploymentRecordBuilder.Build("player", [], sessions).Attendance;
        attendance.Should().Equal(new AttendanceWeek("2026-03-30", 1), new AttendanceWeek("2026-10-26", 1));
    }
}
