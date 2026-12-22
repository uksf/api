using System;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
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
        var record = DeploymentRecordBuilder.Build("player", [], [new MissionSession { FirstEventReceived = Utc(1, 1, 0) }]);
        ((object)record.FieldHours).Should().BeNull();
    }

    private static MissionSession EndedSession(params PlayerPresence[] presence) =>
        new()
        {
            MissionStarted = Utc(1, 1, 10),
            MissionEnded = Utc(1, 1, 14),
            PlayerPresence = [..presence]
        };

    private static PlayerPresence Presence(string uid) =>
        new()
        {
            Uid = uid,
            Connected = Utc(1, 1, 9),
            Disconnected = Utc(1, 1, 12)
        };

    [Fact]
    public void Empty_presence_in_an_ended_session_makes_field_hours_unknown()
    {
        var record = DeploymentRecordBuilder.Build("player", [new PlayerMissionStats()], [EndedSession()]);
        ((object)record.FieldHours).Should().BeNull();
    }

    [Fact]
    public void Null_presence_in_an_ended_session_makes_field_hours_unknown()
    {
        var session = EndedSession();
        session.PlayerPresence = null;
        var record = DeploymentRecordBuilder.Build("player", [new PlayerMissionStats()], [session]);
        ((object)record.FieldHours).Should().BeNull();
    }

    [Fact]
    public void Presence_for_other_players_only_makes_field_hours_unknown()
    {
        var record = DeploymentRecordBuilder.Build("player", [new PlayerMissionStats()], [EndedSession(Presence("other"), Presence("another"))]);
        ((object)record.FieldHours).Should().BeNull();
    }

    [Fact]
    public void One_session_without_this_players_presence_makes_field_hours_unknown()
    {
        var record = DeploymentRecordBuilder.Build(
            "player",
            [new PlayerMissionStats(), new PlayerMissionStats()],
            [EndedSession(Presence("player")), EndedSession(Presence("other"))]
        );
        ((object)record.FieldHours).Should().BeNull();
    }

    [Fact]
    public void This_players_presence_in_an_ended_session_sums_clipped_hours()
    {
        var record = DeploymentRecordBuilder.Build(
            "player",
            [new PlayerMissionStats(), new PlayerMissionStats()],
            [EndedSession(Presence("player"), Presence("other")), EndedSession(Presence("player"))]
        );
        record.FieldHours.Should().Be(4);
    }

    [Fact]
    public void Missing_mission_end_and_last_batch_make_hours_unknown()
    {
        var session = new MissionSession
        {
            FirstEventReceived = Utc(1, 1, 10),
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
            FirstEventReceived = Utc(1, 1, 10),
            LastEventReceived = Utc(1, 1, 12),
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
            new() { FirstEventReceived = Utc(3, 29, 23, 30) },
            new() { FirstEventReceived = Utc(3, 30, 0, 30) },
            new() { FirstEventReceived = Utc(11, 1, 23, 30) }
        ];
        var attendance = DeploymentRecordBuilder.Build("player", [], sessions).Attendance;
        attendance.Should().Equal(new AttendanceWeek("2026-03-30", 1), new AttendanceWeek("2026-10-26", 1));
    }

    [Fact]
    public async Task Running_session_with_performance_event_returns_non_null_hours()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"deployments-{ObjectId.GenerateNewId()}");
        var sessionsContext = new MissionSessionsContext(new MongoCollectionFactory(database), Mock.Of<IEventBus>());
        var clock = new Mock<IClock>();
        var performanceService = new PerformanceService(sessionsContext, Mock.Of<IPlayerMissionStatsContext>(), clock.Object);
        var missionStatsService = new MissionSessionService(sessionsContext, performanceService, Mock.Of<IUksfLogger>());
        var startedAt = Utc(1, 1, 10);

        await missionStatsService.HandleMissionStartedAsync("session-1", "co40_op_eagle", "Altis", "Main", startedAt);
        await missionStatsService.HandlePlayerConnectedAsync("session-1", "player", "Player", startedAt);
        clock.Setup(x => x.UtcNow()).Returns(startedAt.AddMinutes(30));
        await performanceService.HandlePerformanceEventAsync("session-1", [50], [], []);

        var session = await missionStatsService.GetSessionAsync("session-1");
        var record = DeploymentRecordBuilder.Build("player", [new PlayerMissionStats()], [session]);

        record.FieldHours.Should().Be(0.5);
    }
}
