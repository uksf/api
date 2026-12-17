using System.Collections.Generic;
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

public sealed class GameServerMissionEndPushMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task MissionEnded_NotSaved_StoresTheOutcomeThenPushesOnce()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Main",
            ApiPort = 2303,
            ProcessId = 4100,
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "run-a" }
        };
        await context.Add(server);
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<System.Net.Http.IHttpClientFactory>(), skipStatusPoll: true);
        var stats = new Mock<IMissionStatsService>();
        stats.Setup(x => x.HandleMissionEndedAsync(It.IsAny<string>(), It.IsAny<double>(), It.IsAny<System.DateTime>())).Returns(Task.CompletedTask);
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

        await handler.HandleEventAsync(
            new GameServerEvent
            {
                Type = "mission_ended",
                ApiPort = 2303,
                Data = new Dictionary<string, object>
                {
                    { "sessionId", "run-a" },
                    { "duration", "60" },
                    { "saved", false }
                }
            }
        );

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.LastSaveReport.Outcome.Should().Be("not saved");
        Published.Should().ContainSingle();
        Published[0].Server.LastSaveReport.Outcome.Should().Be("not saved");
    }

    [Fact]
    public async Task ShutdownStopping_PushesOnce()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Main",
            ApiPort = 2303,
            ProcessId = 4100,
            Status = new GameServerStatus { Running = true }
        };
        await context.Add(server);
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<System.Net.Http.IHttpClientFactory>(), skipStatusPoll: true);
        var handler = new GameServerEventHandler(
            manager,
            context,
            Mock.Of<IPublishEndpoint>(),
            Mock.Of<IMissionStatsService>(),
            Mock.Of<IPerformanceService>(),
            Mock.Of<IPersistenceSessionsService>(),
            Mock.Of<IUksfLogger>(),
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );

        await handler.HandleEventAsync(
            new GameServerEvent
            {
                Type = "shutdown_stopping",
                ApiPort = 2303,
                Data = new Dictionary<string, object> { { "saveOutcome", "delivered" } }
            }
        );

        Published.Should().ContainSingle();
        Published[0].Server.LastSaveReport.Outcome.Should().Be("delivered");
    }
}
