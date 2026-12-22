using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ResourceMonitor;

public class ResourceServerStateTests
{
    private static readonly DateTime Start = new(2026, 12, 12, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Latest_fps_skips_a_trailing_gap()
    {
        FpsSeries.Latest([40, 41, -5]).Should().Be(41);
        FpsSeries.Latest([-2, -3]).Should().BeNull();
        FpsSeries.Latest([]).Should().BeNull();
        FpsSeries.Latest(null).Should().BeNull();
    }

    [Fact]
    public void Op_run_takes_the_mission_with_the_longest_overlap()
    {
        var run = Run(RunKinds.Op, Start, Start.AddHours(4));
        var spans = new List<MissionSpan>
        {
            new("Range night", "Main", Start.AddMinutes(-10), Start.AddMinutes(20)),
            new("Iron Wake", "Main", Start.AddMinutes(30), Start.AddHours(3)),
            new("", "Main", Start, Start.AddHours(4))
        };

        MissionSpan.NameFor(run, spans).Should().Be("Iron Wake");
    }

    [Fact]
    public void A_longer_session_from_another_server_cannot_beat_the_run_server_session()
    {
        var run = Run(RunKinds.Op, Start, Start.AddHours(4));
        var spans = new List<MissionSpan>
        {
            new("Training", "Training server", Start, Start.AddHours(4)), new("Iron Wake", "Main", Start.AddHours(1), Start.AddHours(2))
        };

        MissionSpan.NameFor(run, spans).Should().Be("Iron Wake");
    }

    [Fact]
    public void Only_another_server_session_gives_no_mission()
    {
        var run = Run(RunKinds.Op, Start, Start.AddHours(4));

        MissionSpan.NameFor(run, [new MissionSpan("Training", "Training server", Start, Start.AddHours(4))]).Should().BeNull();
    }

    [Fact]
    public void An_abandoned_open_session_ends_at_its_last_batch_and_cannot_name_a_later_run()
    {
        var abandoned = new MissionSession
        {
            Mission = "Abandoned",
            Server = "Main",
            MissionStarted = Start.AddDays(-2),
            LastEventReceived = Start.AddDays(-2).AddHours(1)
        };

        var span = MissionSpan.From(abandoned);

        span.End.Should().Be(Start.AddDays(-2).AddHours(1));
        MissionSpan.NameFor(Run(RunKinds.Op, Start, Start.AddHours(2)), [span]).Should().BeNull();
    }

    [Fact]
    public void An_open_session_with_no_recorded_activity_is_skipped()
    {
        MissionSpan.From(
                       new MissionSession
                       {
                           Mission = "Silent",
                           Server = "Main",
                           MissionStarted = Start
                       }
                   )
                   .Should()
                   .BeNull();
    }

    [Fact]
    public void Untracked_run_has_no_mission_name()
    {
        var run = Run(RunKinds.Untracked, Start, Start.AddHours(2));

        MissionSpan.NameFor(run, [new MissionSpan("Iron Wake", "Main", Start, Start.AddHours(2))]).Should().BeNull();
    }

    [Fact]
    public async Task ApplyMissions_names_the_mission_of_a_running_session_that_had_a_performance_event()
    {
        using var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"resources-{ObjectId.GenerateNewId()}");
        var sessionsContext = new MissionSessionsContext(new MongoCollectionFactory(database), Mock.Of<IEventBus>());
        var clock = new Mock<IClock>();
        var performanceService = new PerformanceService(sessionsContext, Mock.Of<IPlayerMissionStatsContext>(), clock.Object);
        var missionStatsService = new MissionSessionService(sessionsContext, performanceService, Mock.Of<IUksfLogger>());
        var startedAt = new DateTime(DateTime.UtcNow.AddMinutes(-30).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);

        await missionStatsService.HandleMissionStartedAsync("session-1", "co40_op_eagle", "Altis", "Main", startedAt);
        clock.Setup(x => x.UtcNow()).Returns(startedAt.AddMinutes(20));
        await performanceService.HandlePerformanceEventAsync("session-1", [50], [], []);

        var run = new ResourceRun
        {
            Id = "run",
            Kind = RunKinds.Op,
            Start = startedAt,
            End = null,
            Instances = ["Main"]
        };
        var summary = ResourceRunSummary.PendingFor(run);
        var state = new ResourceServerState(Mock.Of<IGameServersContext>(), database);

        state.ApplyMissions([run], [summary]);

        summary.Mission.Should().Be("co40_op_eagle");
    }

    private static ResourceRun Run(string kind, DateTime start, DateTime end) =>
        new()
        {
            Id = "run",
            Kind = kind,
            Start = start,
            End = end,
            Instances = ["Main"]
        };
}
