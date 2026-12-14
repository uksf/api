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
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerPidOwnershipTests : GameServerProcessManagerTestBase
{
    private readonly Process _process = Process.GetCurrentProcess();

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
        var live = TestProcess.Sight(server.ServerProcess, server.HeadlessClients[0], new TrackedProcess(7003, HeadlessClientStart));
        _mockProcessUtilities.Setup(x => x.FindProcessById(It.IsAny<int>())).Callback<int>(live.Exit).Returns((Process)null);

        (await _sut.KillAllAsync(_sut.KillAllTargets(), confirmDataLoss: true)).Should().Be(0);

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
