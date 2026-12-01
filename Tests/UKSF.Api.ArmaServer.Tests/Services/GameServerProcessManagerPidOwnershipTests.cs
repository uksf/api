using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerPidOwnershipTests : GameServerProcessManagerTestBase
{
    private readonly Process _process = Process.GetCurrentProcess();

    [Fact]
    public async Task GetAllServerStatusesAsync_DoesNotAdoptAnUntrackedArmaProcessOnTheServerPort()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Main",
            Port = 2302,
            Status = new GameServerStatus()
        };
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer> { server });
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);
        _mockProcessUtilities.Setup(x => x.GetProcessesWithCommandLine(It.IsAny<string>()))
                             .Returns([new ProcessCommandLineInfo(_process.Id, "-config=ServerConfigs/Main.cfg -port=2302 ")]);
        _mockHelpers.Setup(x => x.GetArmaProcessesWithCommandLine())
                    .Returns([new ProcessCommandLineInfo(_process.Id, "-config=ServerConfigs/Main.cfg -port=2302 ")]);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(new HttpClient(new MockHttpMessageHandler(HttpStatusCode.OK)));

        var result = await _sut.GetAllServerStatusesAsync();

        result[0].ProcessId.Should().BeNull();
        result[0].HeadlessClients.Should().BeEmpty();
    }

    [Fact]
    public async Task GetAllServerStatusesAsync_KeepsAServerWhoseStoredPidAndStartTimeStillMatch()
    {
        var startedAt = GameServerProcessManager.CanonicalStartTime(_process.StartTime);
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Main",
            Port = 2302,
            ApiPort = 2403,
            ProcessId = _process.Id,
            ProcessStartedAt = startedAt,
            Status = new GameServerStatus { Running = true }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer> { server });
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>()))
                              .Returns(new HttpClient(new MockHttpMessageHandler(HttpStatusCode.ServiceUnavailable)));

        var result = await _sut.GetAllServerStatusesAsync();

        result[0].ProcessId.Should().Be(_process.Id);
        result[0].ProcessStartedAt.Should().Be(startedAt);
    }

    [Fact]
    public async Task KillAllAsync_KillsOnlyStoredProcessesAndCountsThem()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Main",
            ProcessId = 7001,
            ProcessStartedAt = HeadlessClientStart,
            HeadlessClients = [new(7002, HeadlessClientStart)],
            Status = new GameServerStatus()
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer> { server });
        _mockHelpers.Setup(x => x.GetArmaProcessesWithCommandLine()).Returns([new ProcessCommandLineInfo(7003, "-port=2302 ")]);
        _mockProcessUtilities.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns((Process)null);

        (await _sut.KillAllAsync(confirmDataLoss: true)).Should().Be(0);

        _mockProcessUtilities.Verify(x => x.FindProcessById(7001), Times.AtLeastOnce);
        _mockProcessUtilities.Verify(x => x.FindProcessById(7002), Times.AtLeastOnce);
        _mockProcessUtilities.Verify(x => x.FindProcessById(7003), Times.Never);
        server.ProcessId.Should().BeNull();
    }

    [Fact]
    public void GetInstanceCount_CountsStoredServerAndHeadlessClientProcesses()
    {
        _mockContext.Setup(x => x.Get())
        .Returns(
            new List<DomainGameServer>
            {
                new()
                {
                    Id = "s1",
                    ProcessId = 1,
                    HeadlessClients = [new(2, HeadlessClientStart), new(3, HeadlessClientStart)]
                },
                new() { Id = "s2" }
            }
        );

        _sut.GetInstanceCount().Should().Be(3);
    }
}
