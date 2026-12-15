using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerGracefulStopTests : GameServerProcessManagerTestBase
{
    [Theory]
    [InlineData(true, false, "session", StopPhase.None, true)]
    [InlineData(false, true, null, StopPhase.None, false)]
    [InlineData(true, false, null, StopPhase.None, false)]
    [InlineData(true, false, "session", StopPhase.Ending, false)]
    public async Task GracefulStopSendsShutdownOnlyToALoadedServerAndNeverKills(bool running, bool launching, string session, StopPhase phase, bool expected)
    {
        var process = Process.GetCurrentProcess();
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ApiPort = 2303,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process)!.Value,
            Status = new GameServerStatus
            {
                Running = running,
                Launching = launching,
                CurrentMissionSessionId = session,
                StopPhase = phase
            }
        };
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var shutdowns = new MockHttpMessageHandler(HttpStatusCode.OK);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(shutdowns, false));
        TestProcess.Sight(server.ServerProcess);

        var started = await _sut.StopGracefullyAsync(server);

        started.Should().Be(expected);
        shutdowns.RequestCount.Should().Be(expected ? 1 : 0);
        shutdowns.LastRequestUri.Should().Be(expected ? "http://127.0.0.1:2303/command" : null);
        server.ProcessId.Should().Be(process.Id);
        server.Status.StopPhase.Should().Be(expected ? StopPhase.Ending : phase);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
