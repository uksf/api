using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using EphemeralMongo;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public abstract class GameServerMongoHarness : IDisposable
{
    private readonly IMongoRunner _runner = TestMongo.Start();
    protected readonly IMongoDatabase Database;
    protected readonly MongoDB.Driver.IMongoCollection<DomainGameServer> Stored;
    protected readonly List<GameServerUpdate> Published = [];
    protected readonly List<GameServersUpdate> PublishedAll = [];

    protected GameServerMongoHarness()
    {
        Database = new MongoClient(_runner.ConnectionString).GetDatabase($"gameservers-{ObjectId.GenerateNewId()}");
        Stored = Database.GetCollection<DomainGameServer>("gameServers");
    }

    public void Dispose() => _runner.Dispose();

    protected GameServersContext CreateContext()
    {
        var factory = new MongoCollectionFactory(Database);
        var eventBus = Mock.Of<IEventBus>();
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("USE_MEMORY_DATA_CACHE")).Returns(true);
        var withVariables = typeof(GameServersContext).GetConstructor([typeof(IMongoCollectionFactory), typeof(IEventBus), typeof(IVariablesService)]);
        if (withVariables is not null)
        {
            return (GameServersContext)withVariables.Invoke([factory, eventBus, variables.Object]);
        }

        return (GameServersContext)typeof(GameServersContext).GetConstructor([typeof(IMongoCollectionFactory), typeof(IEventBus)])!.Invoke([factory, eventBus]);
    }

    protected GameServerProcessManager CreateManager(
        GameServersContext context,
        IProcessUtilities processes,
        IHttpClientFactory http,
        bool skipStatusPoll,
        Action<Mock<IGameServerHelpers>> configureHelpers = null
    )
    {
        var client = new Mock<IServersClient>();
        client.Setup(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()))
              .Callback<GameServerUpdate>(update =>
                  {
                      lock (Published)
                      {
                          Published.Add(update);
                      }
                  }
              )
              .Returns(Task.CompletedTask);
        client.Setup(x => x.ReceiveServersUpdate(It.IsAny<GameServersUpdate>()))
              .Callback<GameServersUpdate>(update =>
                  {
                      lock (PublishedAll)
                      {
                          PublishedAll.Add(update);
                      }
                  }
              )
              .Returns(Task.CompletedTask);
        client.Setup(x => x.ReceiveInstanceCount(It.IsAny<int>())).Returns(Task.CompletedTask);
        var clients = new Mock<IHubClients<IServersClient>>();
        clients.Setup(x => x.All).Returns(client.Object);
        var hub = new Mock<IHubContext<ServersHub, IServersClient>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        var helpers = new Mock<IGameServerHelpers>();
        helpers.Setup(x => x.StripMilliseconds(It.IsAny<TimeSpan>())).Returns<TimeSpan>(span => span);
        configureHelpers?.Invoke(helpers);
        var logs = new Mock<IRptLogService>();
        logs.Setup(x => x.GetLogSources(It.IsAny<DomainGameServer>())).Returns([]);
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetFeatureState("SKIP_SERVER_STATUS")).Returns(skipStatusPoll);
        return new GameServerProcessManager(
            context,
            helpers.Object,
            processes,
            http,
            hub.Object,
            Mock.Of<IMissionsService>(),
            logs.Object,
            Mock.Of<IMissionSessionService>(),
            Mock.Of<IMissionSessionCaptureService>(),
            variables.Object,
            Mock.Of<IUksfLogger>(),
            Mock.Of<IMissionFileAoService>(),
            new TelemetryService(new TelemetryMemoryIndex(), new ConfigurationBuilder().Build())
        );
    }

    protected static ActionCleanupRunningServers CreateCleanup(IGameServerProcessManager processManager, IGameServersContext context)
    {
        var constructor = typeof(ActionCleanupRunningServers).GetConstructors().Single();
        var args = constructor.GetParameters().Select(parameter => Argument(parameter.ParameterType, processManager, context)).ToArray();
        return (ActionCleanupRunningServers)constructor.Invoke(args);
    }

    private static object Argument(Type type, IGameServerProcessManager processManager, IGameServersContext context)
    {
        if (type == typeof(IGameServerProcessManager)) return processManager;
        if (type == typeof(IGameServersContext)) return context;
        if (type == typeof(IUksfLogger)) return Mock.Of<IUksfLogger>();
        if (type == typeof(ISchedulerService)) return Mock.Of<ISchedulerService>();
        if (type == typeof(IVariablesService)) return Mock.Of<IVariablesService>();
        if (type == typeof(IClock)) return Mock.Of<IClock>();
        throw new InvalidOperationException(type.Name);
    }

    protected sealed class PollHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
