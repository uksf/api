using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MassTransit;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleReportMongoTests : GameServerMongoHarness
{
    private static readonly DateTime Started = new(2026, 12, 18, 17, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime CaptureAt = new(2026, 12, 18, 18, 0, 1, DateTimeKind.Utc);
    private static readonly DateTime DrainAt = new(2026, 12, 18, 18, 0, 8, DateTimeKind.Utc);
    private static readonly DateTime OpenAt = new(2026, 12, 18, 18, 0, 2, DateTimeKind.Utc);
    private static readonly DateTime SealAt = new(2026, 12, 18, 18, 0, 9, DateTimeKind.Utc);
    private static readonly DateTime MissionAt = new(2026, 12, 18, 18, 5, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Lifecycle_StoresTheGoalAndOrderedPhasesAndPublishesThem()
    {
        var (handler, reader, server) = await Start();

        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:00:00.000Z", ("goal", "end"), ("phase", "")));
        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:00:08.000Z", ("goal", "end"), ("phase", "drain")));
        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:00:01.000Z", ("goal", "end"), ("phase", "capture")));

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.LifecycleGoal.Should().Be("end");
        stored.LifecyclePhase.Should().Be("drain");
        stored.LifecyclePhaseAt.Should().Be(DrainAt);
        stored.LifecyclePhases.Select(phase => $"{phase.Goal}:{phase.Phase}").Should().Equal("end:capture", "end:drain");
        var published = Published.Last().Server;
        published.LifecycleGoal.Should().Be("end");
        published.LifecyclePhase.Should().Be("drain");
        published.LifecyclePhaseAt.Should().Be(DrainAt);
        var read = (await reader.ReadAsync()).Single();
        read.Goal.Should().Be("end");
        read.Phase.Should().Be("drain");
        read.PhaseAt.Should().Be(DrainAt);
        read.Phases.Select(phase => $"{phase.Goal}:{phase.Phase}").Should().Equal("end:capture", "end:drain");
    }

    [Fact]
    public async Task Lifecycle_SamePhaseGoalChangeDoesNotAddAPhaseOrResetItsTime()
    {
        var (handler, _, server) = await Start();

        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:00:01.000Z", ("goal", "restart"), ("phase", "shutdown")));
        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:00:08.000Z", ("goal", "shutdown"), ("phase", "shutdown")));

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.LifecycleGoal.Should().Be("shutdown");
        stored.LifecyclePhase.Should().Be("shutdown");
        stored.LifecyclePhaseAt.Should().Be(CaptureAt);
        stored.LifecyclePhases.Select(phase => $"{phase.Goal}:{phase.Phase}").Should().Equal("restart:shutdown");
    }

    [Fact]
    public async Task LifecycleProducer_StoresRoleThenSealAndPublishesBoth()
    {
        var (handler, reader, server) = await Start();

        await handler.HandleEventAsync(Event("lifecycle_producer", "2026-12-18T18:00:02.000Z", ("id", 1L), ("role", "server")));
        await handler.HandleEventAsync(Event("lifecycle_producer", "2026-12-18T18:00:09.000Z", ("id", 1.0d), ("seal", "done")));
        await handler.HandleEventAsync(Event("lifecycle_producer", "2026-12-18T18:00:03.000Z", ("id", 3L), ("role", "hc")));

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.LifecycleProducers.Select(producer => $"{producer.Id}:{producer.Role}:{producer.Seal}").Should().Equal("1:server:done", "3:hc:");
        var published = Published.Last().Server.LifecycleProducers.Select(producer => $"{producer.Id}:{producer.Role}:{producer.Seal}");
        published.Should().Equal("1:server:done", "3:hc:");
        var read = (await reader.ReadAsync()).Single().ReportedProducers.Select(producer => $"{producer.Id}:{producer.Role}:{producer.Seal}");
        read.Should().Equal("1:server:done", "3:hc:");
        stored.LifecycleProducers.Single(producer => producer.Id == 1).At.Should().Be(SealAt);
        stored.LifecycleProducers.Single(producer => producer.Id == 3).At.Should().Be(new DateTime(2026, 12, 18, 18, 0, 3, DateTimeKind.Utc));
    }

    [Fact]
    public async Task MissionStarted_ClearsLifecycleAndDropsAnOlderEvent()
    {
        var (handler, reader, server) = await Start();
        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:00:01.000Z", ("goal", "end"), ("phase", "capture")));
        await handler.HandleEventAsync(Event("lifecycle_producer", "2026-12-18T18:00:02.000Z", ("id", 2L), ("role", "client"), ("seal", "done")));

        await handler.HandleEventAsync(Event("mission_started", "2026-12-18T18:05:00.000Z", ("sessionId", "run-b"), ("mission", "op"), ("map", "Altis")));
        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:00:01.000Z", ("goal", "restart"), ("phase", "freeze")));

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.LifecycleGoal.Should().BeNull();
        stored.LifecyclePhase.Should().BeNull();
        stored.LifecyclePhases.Should().BeEmpty();
        stored.LifecycleProducers.Should().BeEmpty();
        stored.LifecycleEpoch.Should().Be(MissionAt);
        Published.Last().Server.LifecyclePhase.Should().BeNull();
        (await reader.ReadAsync()).Single().Phases.Should().BeEmpty();

        await handler.HandleEventAsync(Event("lifecycle", "2026-12-18T18:05:01.000Z", ("goal", "shutdown"), ("phase", "admitStop")));

        stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.LifecycleGoal.Should().Be("shutdown");
        stored.LifecyclePhase.Should().Be("admitStop");
        stored.LifecyclePhases.Select(phase => phase.Phase).Should().Equal("admitStop");
    }

    [Fact]
    public async Task OldModpack_ShutdownStopping_LeavesLifecycleEmptyAndStillStoresTheSave()
    {
        var (handler, reader, server) = await Start();

        await handler.HandleEventAsync(
            new GameServerEvent
            {
                Type = "shutdown_stopping",
                ApiPort = 2303,
                Data = new Dictionary<string, object> { { "saveOutcome", "delivered" } }
            }
        );

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.LastSaveReport.Outcome.Should().Be("delivered");
        stored.LifecycleGoal.Should().BeNull();
        stored.LifecyclePhase.Should().BeNull();
        stored.LifecyclePhases.Should().BeNullOrEmpty();
        stored.LifecycleProducers.Should().BeNullOrEmpty();
        var read = (await reader.ReadAsync()).Single();
        read.Goal.Should().BeNull();
        read.Phase.Should().BeNull();
        read.ReportedProducers.Should().BeEmpty();
        read.LastSaveReport.Outcome.Should().Be("delivered");
    }

    private async Task<(GameServerEventHandler Handler, GameServerLifecycleReader Reader, DomainGameServer Server)> Start()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Main",
            ApiPort = 2303,
            ProcessId = 4100,
            ProcessStartedAt = Started,
            Status = new GameServerStatus { Running = true }
        };
        await context.Add(server);
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);
        var stats = new Mock<IMissionStatsService>();
        stats.Setup(x => x.HandleMissionStartedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
             .Returns(Task.CompletedTask);
        var handler = new GameServerEventHandler(
            manager,
            context,
            Mock.Of<IPublishEndpoint>(),
            stats.Object,
            Mock.Of<IPerformanceService>(),
            Mock.Of<IPersistenceSessionsService>(),
            Mock.Of<IUksfLogger>(),
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );
        return (handler, new GameServerLifecycleReader(context, Database), server);
    }

    private static GameServerEvent Event(string type, string at, params (string Key, object Value)[] fields)
    {
        var data = new Dictionary<string, object> { { "enqueueAt", at } };
        foreach (var (key, value) in fields)
        {
            data[key] = value;
        }

        return new GameServerEvent
        {
            Type = type,
            ApiPort = 2303,
            Data = data
        };
    }
}
