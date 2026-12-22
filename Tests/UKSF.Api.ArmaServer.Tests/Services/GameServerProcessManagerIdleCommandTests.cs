using System;
using System.Collections.Generic;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerIdleCommandTests : GameServerProcessManagerTestBase
{
    private readonly RecordingHandler _handler = new();
    private readonly Process _process = Process.GetCurrentProcess();

    public GameServerProcessManagerIdleCommandTests()
    {
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handler, disposeHandler: false));
    }

    [Theory]
    [InlineData("[[\"players\",[]]]")]
    [InlineData("[[\"players\",[]],[\"checksIdleShutdown\",false]]")]
    [InlineData("[[\"players\",[\"Ada\"]],[\"checksIdleShutdown\",true]]")]
    public async Task StopIfIdleAsync_LeavesAnOlderOrOccupiedServerRunning(string status)
    {
        var server = RunningServer();
        _servers.Add(server);
        _handler.ServerStatus = status;

        await _sut.StopIfIdleAsync(server.Id);

        _handler.Posts.Should().BeEmpty();
        server.Status.StopPhase.Should().Be(StopPhase.None);
        await _sut.StopServerAsync(server);
        _handler.Posts.Should().Equal("[\"shutdown\"]");
    }

    [Fact]
    public async Task StopIfIdleAsync_SendsAnIdleShutdownAndOperatorStopDoesNot()
    {
        var server = RunningServer();
        _servers.Add(server);

        await _sut.StopIfIdleAsync(server.Id);
        var idle = _handler.Posts.Should().ContainSingle().Subject;
        idle.Should().Be("[\"shutdown\",\"idle\"]");

        _handler.Posts.Clear();

        await _sut.StopServerAsync(server);

        _handler.Posts.Should().ContainSingle().Which.Should().Be("[\"shutdown\"]");
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task IdleDeliveryWithoutAcknowledgement_StillPublishesJoiningPlayers()
    {
        var server = RunningServer();
        _servers.Add(server);
        await _sut.StopIfIdleAsync(server.Id);
        await _sut.HandleServerStatusAsync(server.ApiPort, new() { ["players"] = new List<object> { "Ada" } });
        await _sut.CheckServer(server);

        _handler.Posts.Should().Equal("[\"shutdown\",\"idle\"]");
        server.Status.StopPhase.Should().Be(StopPhase.None);
        server.Status.StopRequestedAt.Should().BeNull();
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.Is<GameServerUpdate>(u => u.Server.Status.Players.Contains("Ada"))), Times.Once);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task IdleAcknowledgement_StartsStoppingOnce()
    {
        var server = RunningServer();
        _servers.Add(server);
        await _sut.StopIfIdleAsync(server.Id);
        server.Status.StopPhase.Should().Be(StopPhase.None);
        await _sut.AdvanceStopPhaseAsync(server.ApiPort, StopPhase.Ending, "shutdown_ending");
        await _sut.AdvanceStopPhaseAsync(server.ApiPort, StopPhase.Ending, "shutdown_ending");
        server.Status.StopPhase.Should().Be(StopPhase.Ending);
        server.Status.StopPhaseEnteredAt.Should().NotBeNull();
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()), Times.Once);
        _handler.Posts.Should().Equal("[\"shutdown\",\"idle\"]");
    }

    private GameServersController Controller(DomainGameServer requested)
    {
        var servers = new Mock<IGameServersService>();
        servers.Setup(x => x.GetServer(requested.Id)).Returns(requested);
        var http = new Mock<IHttpContextService>();
        http.Setup(x => x.UserHasPermission(It.IsAny<string>())).Returns(true);
        return new GameServersController(
            servers.Object,
            _sut,
            _mockMissionsService.Object,
            _mockRptLogService.Object,
            _mockLogger.Object,
            http.Object,
            null,
            _mockMissionFileAo.Object
        );
    }

    [Fact]
    public async Task OperatorAfterRestart_CanResendUnacknowledgedStopWithoutResettingTimer()
    {
        var server = RunningServer();
        _servers.Add(server);
        var requested = DateTime.UtcNow.AddMinutes(-5);
        server.Status.StopPhase = StopPhase.Ending;
        server.Status.StopRequestedAt = requested;
        await _sut.CheckServer(server);
        _handler.Posts.Should().BeEmpty();
        await Controller(server).StopServer(server.Id);
        _handler.Posts.Should().Equal("[\"shutdown\"]");
        server.Status.StopRequestedAt.Should().Be(requested);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Theory]
    [InlineData(StopPhase.Ending, true)]
    [InlineData(StopPhase.Saving, true)]
    [InlineData(StopPhase.Ending, false)]
    public async Task OperatorCannotResendToAcknowledgedOrReplacedProcess(StopPhase phase, bool acknowledged)
    {
        var server = RunningServer();
        server.Status.StopPhase = phase;
        if (acknowledged) server.Status.StopPhaseEnteredAt = DateTime.UtcNow;
        var current = RunningServer();
        current.ProcessId++;
        _servers.Add(acknowledged ? server : current);
        var stop = () => Controller(server).StopServer(server.Id);
        await stop.Should().ThrowAsync<BadRequestException>();
        _handler.Posts.Should().BeEmpty();
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task Monitor_AfterRestart_DoesNotRetryAnUnacknowledgedIdleStop()
    {
        var server = RunningServer();
        _servers.Add(server);
        await _sut.StopIfIdleAsync(server.Id);
        _handler.Posts.Should().ContainSingle().Which.Should().Be("[\"shutdown\",\"idle\"]");

        server.Status.StopPhase = StopPhase.Ending;
        server.Status.StopRequestedAt = DateTime.UtcNow.AddMinutes(-5);
        var restarted = new GameServerProcessManagerIdleCommandTests();
        restarted._servers.Add(server);
        await restarted._sut.CheckServer(server);

        restarted._handler.Posts.Should().BeEmpty();
    }

    [Fact]
    public async Task StopServerAsync_WhenTheCommandIsRefused_LogsTheStatusAndCommand()
    {
        _handler.Status = HttpStatusCode.Conflict;
        var server = RunningServer();
        _servers.Add(server);

        await _sut.StopServerAsync(server);

        _mockLogger.Verify(
            x => x.LogWarning(It.Is<string>(message => message.Contains(server.Name) && message.Contains("[\"shutdown\"]") && message.Contains("409"))),
            Times.Once
        );
        server.ProcessId.Should().Be(_process.Id);
    }

    private DomainGameServer RunningServer()
    {
        var server = new DomainGameServer
        {
            Id = "night",
            Name = "Night",
            ApiPort = 2303,
            ProcessId = _process.Id,
            ProcessStartedAt = TestProcess.StartedAt(_process),
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "sess-1" }
        };
        TestProcess.Sight(server.ServerProcess);
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);
        return server;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string ServerStatus { get; set; } = "[[\"players\",[]],[\"checksIdleShutdown\",true]]";
        public List<string> Posts { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Post)
            {
                Posts.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            }

            var body = request.RequestUri?.AbsolutePath == "/server" ? ServerStatus : "";
            return new HttpResponseMessage(Status) { Content = new StringContent(body) };
        }
    }
}
