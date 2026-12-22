using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServersStopAllPathTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task StopAllSendsTheOperatorShutdownAndDoesNotKill()
    {
        var process = Process.GetCurrentProcess();
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Main",
            ApiPort = 2303,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process)!.Value,
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "session" }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.Get()).Returns(_servers);
        _mockProcessUtilities.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        _mockServersClient.Setup(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>())).Returns(Task.CompletedTask);
        var shutdowns = new RecordingHandler();
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(shutdowns, false));
        TestProcess.Sight(server.ServerProcess);

        var result = await Controller(server).StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s1", "Main"));
        result.NotStopped.Should().BeEmpty();
        shutdowns.Count.Should().Be(1);
        shutdowns.Uri.Should().Be("http://127.0.0.1:2303/command");
        shutdowns.Body.Should().Be("[\"shutdown\"]");
        server.Status.StopPhase.Should().Be(StopPhase.Ending);
        server.ProcessId.Should().Be(process.Id);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task AHeldServerLockIsNamedAndTheNextServerStillStops()
    {
        var locked = new DomainGameServer
        {
            Id = "locked",
            Name = "Locked",
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "session-locked" }
        };
        var next = new DomainGameServer
        {
            Id = "next",
            Name = "Next",
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "session-next" }
        };
        _servers.Add(locked);
        _servers.Add(next);
        _mockContext.Setup(x => x.Get()).Returns(_servers);
        _mockServersClient.Setup(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>())).Returns(Task.CompletedTask);
        var gate = (SemaphoreSlim)typeof(GameServerProcessManager).GetMethod("GetServerLock", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(
            _sut,
            ["locked"]
        )!;
        await gate.WaitAsync();
        try
        {
            var result = await Controller(locked, next).StopAllServers();

            result.NotStopped.Should().Equal(new GameServerStopAllRefused("locked", "Locked", "server lock is held"));
            result.Stopped.Should().Equal(new GameServerStopAllStopped("next", "Next"));
            next.Status.StopPhase.Should().Be(StopPhase.Ending);
            locked.Status.StopPhase.Should().Be(StopPhase.None);
            _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        }
        finally
        {
            gate.Release();
        }
    }

    private GameServersController Controller(params DomainGameServer[] servers)
    {
        var gameServers = new Mock<IGameServersService>();
        gameServers.Setup(x => x.GetServers()).Returns(new List<DomainGameServer>(servers));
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
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int Count { get; private set; }
        public string Uri { get; private set; }
        public string Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            Uri = request.RequestUri?.ToString();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
