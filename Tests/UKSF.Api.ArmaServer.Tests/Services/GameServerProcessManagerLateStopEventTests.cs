using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerLateStopEventTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task AdvanceStopPhaseAsync_AfterTheExitedRowWasReset_LeavesItReset()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Gone",
            ApiPort = 2303,
            ProcessId = 1234,
            ProcessStartedAt = HeadlessClientStart,
            Status = new GameServerStatus
            {
                Running = true,
                StopPhase = StopPhase.Stopping,
                StopPhaseEnteredAt = DateTime.UtcNow
            }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(1234)).Returns((Process)null);
        TestProcess.Sight();

        await _sut.CheckServer(server);

        server.ProcessId.Should().BeNull();
        server.Status.StopPhase.Should().Be(StopPhase.None);
        server.Status.Running.Should().BeFalse();

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Stopping, "shutdown_stopping");

        server.ProcessId.Should().BeNull();
        server.Status.StopPhase.Should().Be(StopPhase.None);
        server.Status.Running.Should().BeFalse();
        server.Status.Launching.Should().BeFalse();
    }
}
