using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerMonitorDedicatedExitTests : GameServerProcessManagerTestBase
{
    public static TheoryData<StopPhase> DedicatedExits => [StopPhase.None, StopPhase.Stopping];

    [Theory]
    [MemberData(nameof(DedicatedExits))]
    public async Task DedicatedExit_ResetsTheRowAndFinalisesTheSession(StopPhase phase)
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            ProcessStartedAt = HeadlessClientStart,
            Status = new GameServerStatus
            {
                Running = true,
                CurrentMissionSessionId = "sess-1",
                StopPhase = phase
            }
        };
        _servers.Add(server);
        TestProcess.Sight();
        var reads = 0;
        _mockContext.Setup(x => x.Get()).Returns(() => ++reads == 1 ? [server] : new List<DomainGameServer>());

        _sut.EnsureMonitorRunning();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (server.ProcessId is not null && DateTime.UtcNow < deadline) await Task.Delay(20);

        server.ProcessId.Should().BeNull();
        server.Status.StopPhase.Should().Be(StopPhase.None);
        _mockMissionSessionService.Verify(x => x.FinaliseKilledSessionAsync("sess-1"), Times.Once);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
