using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerMonitorHeadlessClientTests : GameServerProcessManagerTestBase
{
    private static readonly TrackedProcess LiveHeadlessClient = new(5001, HeadlessClientStart);
    private static readonly TrackedProcess GoneHeadlessClient = new(5002, HeadlessClientStart);

    public static TheoryData<StopPhase> DedicatedExits => [StopPhase.None, StopPhase.Stopping];

    [Theory]
    [MemberData(nameof(DedicatedExits))]
    public async Task DedicatedExit_ResetsTheRowAndKeepsTheLiveHeadlessClientWithoutSignallingAnything(StopPhase phase)
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            ProcessStartedAt = HeadlessClientStart,
            HeadlessClients = [LiveHeadlessClient, GoneHeadlessClient],
            Status = new GameServerStatus
            {
                Running = true,
                CurrentMissionSessionId = "sess-1",
                StopPhase = phase
            }
        };
        _servers.Add(server);
        TestProcess.Sight(LiveHeadlessClient);
        var reads = 0;
        _mockContext.Setup(x => x.Get()).Returns(() => ++reads == 1 ? [server] : new List<DomainGameServer>());

        _sut.EnsureMonitorRunning();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (server.ProcessId is not null && DateTime.UtcNow < deadline) await Task.Delay(20);

        server.ProcessId.Should().BeNull();
        server.Status.StopPhase.Should().Be(StopPhase.None);
        server.HeadlessClients.Should().Equal(LiveHeadlessClient);
        _mockMissionStatsService.Verify(x => x.FinaliseKilledSessionAsync("sess-1"), Times.Once);
        _mockProcessUtilities.Verify(x => x.FindProcessById(It.IsAny<int>()), Times.Never);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
