using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerMissionStopTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task StopServerAsync_WhenTheMissionStartedButTheSessionIsNotRecorded_SendsShutdownAndDoesNotKill()
    {
        var process = Process.GetCurrentProcess();
        var handler = new MockHttpMessageHandler(HttpStatusCode.OK);
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Live",
            ApiPort = 2303,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process),
            Status = new GameServerStatus { Running = true, Mission = "operation-one" }
        };
        _servers.Add(server);
        TestProcess.Sight(server.ServerProcess);
        _mockProcessUtilities.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler));

        await _sut.StopServerAsync(server);

        handler.RequestCount.Should().Be(1);
        handler.LastRequestUri.Should().Be("http://127.0.0.1:2303/command");
        server.ProcessId.Should().Be(process.Id);
        server.Status.StopPhase.Should().Be(StopPhase.Ending);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Theory]
    [InlineData(null, StopPhase.None)]
    [InlineData("", StopPhase.None)]
    [InlineData("", StopPhase.Ending)]
    public async Task StopServerAsync_WithNoMissionName_SendsShutdownAndDoesNotKill(string mission, StopPhase phase)
    {
        var process = Process.GetCurrentProcess();
        var handler = new MockHttpMessageHandler(HttpStatusCode.OK);
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Handshake",
            ApiPort = 2303,
            ProcessId = process.Id,
            ProcessStartedAt = TestProcess.StartedAt(process),
            Status = new GameServerStatus
            {
                Running = true,
                Mission = mission,
                StopPhase = phase
            }
        };
        _servers.Add(server);
        TestProcess.Sight(server.ServerProcess);
        _mockProcessUtilities.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler));

        await _sut.StopServerAsync(server);

        handler.RequestCount.Should().Be(1);
        server.ProcessId.Should().Be(process.Id);
        server.Status.StopPhase.Should().Be(StopPhase.Ending);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task StopServerAsync_WithNoRecordedIdentityAndEmptyMission_ClearsTheRow()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Empty",
            ProcessId = 4242,
            Status = new GameServerStatus { Running = true, Mission = "" }
        };
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(4242)).Returns((Process)null);

        await _sut.StopServerAsync(server);

        server.ProcessId.Should().BeNull();
        server.Status.Running.Should().BeFalse();
        server.Status.StopPhase.Should().Be(StopPhase.None);
        _mockHttpClientFactory.Verify(x => x.CreateClient(It.IsAny<string>()), Times.Never);
    }
}
