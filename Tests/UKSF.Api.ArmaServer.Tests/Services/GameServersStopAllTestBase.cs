using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.Tests.Services;

public abstract class GameServersStopAllTestBase : GameServerProcessManagerTestBase
{
    protected const string MainShutdown = "http://127.0.0.1:2303/command [\"shutdown\"]";
    protected static readonly TrackedProcess MainProcess = new(4101, HeadlessClientStart);
    protected readonly List<string> _posts = [];
    protected Func<HttpResponseMessage> _respond = () => new HttpResponseMessage(HttpStatusCode.OK);

    protected GameServersStopAllTestBase()
    {
        _mockContext.Setup(x => x.Get()).Returns([]);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new RecordingHandler(this)));
    }

    protected static DomainGameServer MainServer() => Server("s1", "Main", 2303, MainProcess);

    protected static DomainGameServer Server(string id, string name, int apiPort, TrackedProcess process)
    {
        var server = new DomainGameServer
        {
            Id = id,
            Name = name,
            ApiPort = apiPort,
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = $"session-{id}" }
        };
        TestProcess.Assign(server, process);
        return server;
    }

    protected Task<GameServerStopAllResult> StopAll(params DomainGameServer[] snapshot)
    {
        var gameServers = new Mock<IGameServersService>();
        gameServers.Setup(x => x.GetServers()).Returns(snapshot.ToList());
        var controller = new GameServersController(
            gameServers.Object,
            _sut,
            _mockMissionsService.Object,
            _mockRptLogService.Object,
            _mockLogger.Object,
            Mock.Of<IHttpContextService>(),
            Mock.Of<IGameServerLaunchService>(),
            _mockMissionFileAo.Object
        );
        return controller.StopAllServers(JsonSerializer.SerializeToElement(new { confirm = true }));
    }

    protected async Task MainIsStoppedWithOneShutdown()
    {
        var result = await StopAll(MainServer());

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s1", "Main"));
        result.NotStopped.Should().BeEmpty();
        _posts.Should().Equal(MainShutdown);
    }

    protected async Task MainIsRefused(string reason, params string[] posts)
    {
        var result = await StopAll(MainServer());

        result.Stopped.Should().BeEmpty();
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "Main", reason));
        _posts.Should().Equal(posts);
    }

    private sealed class RecordingHandler(GameServersStopAllTestBase test) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            test._posts.Add($"{request.RequestUri} {await request.Content!.ReadAsStringAsync(cancellationToken)}");
            return test._respond();
        }
    }
}
