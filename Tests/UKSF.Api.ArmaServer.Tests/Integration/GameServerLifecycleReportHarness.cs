using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public abstract class GameServerLifecycleReportHarness : GameServerMongoHarness
{
    protected const int Port = 2303;
    protected static readonly DateTime Started = new(2026, 12, 18, 17, 0, 0, DateTimeKind.Utc);

    protected readonly Mock<IUksfLogger> Logger = new();
    protected int LifecycleSignals;

    protected sealed record Harness(
        GameServerEventHandler Handler,
        GameServerLifecycleReader Reader,
        GameServerProcessManager Manager,
        GameServersContext Context,
        DomainGameServer Server
    );

    protected async Task<Harness> Start(IGameServerLifecycleReports reports = null, string session = null)
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Main",
            ApiPort = Port,
            ProcessId = 4100,
            ProcessStartedAt = Started,
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = session }
        };
        await context.Add(server);
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);
        var stats = new Mock<IMissionSessionService>();
        stats.Setup(x => x.HandleMissionStartedAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTime>()))
             .Returns(Task.CompletedTask);
        var handler = new GameServerEventHandler(
            manager,
            context,
            stats.Object,
            Mock.Of<IPerformanceService>(),
            Mock.Of<IPersistenceSessionsService>(),
            Logger.Object,
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>(),
            null,
            reports ?? new GameServerLifecycleReports(Database, SignalHub(Task.CompletedTask))
        );
        return new Harness(handler, new GameServerLifecycleReader(context, Database), manager, context, server);
    }

    protected IHubContext<ServersHub, IServersClient> SignalHub(Task signal)
    {
        var client = new Mock<IServersClient>();
        client.Setup(x => x.ReceiveLifecycleChanged()).Callback(() => LifecycleSignals++).Returns(signal);
        var clients = new Mock<IHubClients<IServersClient>>();
        clients.Setup(x => x.All).Returns(client.Object);
        var hub = new Mock<IHubContext<ServersHub, IServersClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        return hub.Object;
    }

    protected static GameServerEvent Event(string type, string at, params (string Key, object Value)[] fields)
    {
        var data = new Dictionary<string, object> { { "enqueueAt", at } };
        foreach (var (key, value) in fields)
        {
            data[key] = value;
        }

        return new GameServerEvent
        {
            Type = type,
            ApiPort = Port,
            Data = data
        };
    }

    protected static GameServerEvent Goal(string run, double sequence, string at, string goal) =>
        Event("lifecycle_goal", at, ("run", run), ("seq", sequence), ("goal", goal));

    protected static GameServerEvent Phase(string run, double sequence, string at, string goal, string phase) =>
        Event("lifecycle_phase", at, ("run", run), ("seq", sequence), ("goal", goal), ("phase", phase));

    protected static GameServerEvent Participant(string run, double sequence, string at, string name, string phase, string result, string detail) =>
        Event("lifecycle_participant", at, ("run", run), ("seq", sequence), ("name", name), ("phase", phase), ("result", result), ("detail", detail));

    protected static GameServerEvent Producer(string run, double sequence, string at, double id, string field, object value) =>
        Event("lifecycle_producer", at, ("run", run), ("seq", sequence), ("id", id), (field, value));

    protected static GameServerEvent MissionStarted(string run, string at) =>
        Event("mission_started", at, ("sessionId", run), ("mission", "op"), ("map", "Altis"));
}
