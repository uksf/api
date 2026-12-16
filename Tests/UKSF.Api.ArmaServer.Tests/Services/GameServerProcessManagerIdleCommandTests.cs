using System.Collections.Generic;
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
        server.Status.StopPhase = StopPhase.None;
        server.Status.StopRequestedAt = null;
        server.Status.StopPhaseEnteredAt = null;

        await _sut.StopServerAsync(server);

        _handler.Posts.Should().ContainSingle().Which.Should().Be("[\"shutdown\"]");
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task Monitor_AfterRestart_DoesNotRetryAnUnacknowledgedIdleStop()
    {
        var server = RunningServer();
        _servers.Add(server);
        await _sut.StopIfIdleAsync(server.Id);
        _handler.Posts.Should().ContainSingle().Which.Should().Be("[\"shutdown\",\"idle\"]");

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
