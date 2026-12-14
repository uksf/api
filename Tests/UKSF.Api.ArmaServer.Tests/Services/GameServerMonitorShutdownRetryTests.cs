using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerMonitorShutdownRetryTests : GameServerProcessManagerTestBase
{
    private readonly MockHttpMessageHandler _handler = new(HttpStatusCode.OK);

    public GameServerMonitorShutdownRetryTests()
    {
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(_handler));
    }

    [Theory]
    [InlineData(StopPhase.None, false, 0)]
    [InlineData(StopPhase.Ending, false, 1)]
    [InlineData(StopPhase.Ending, true, 0)]
    [InlineData(StopPhase.Saving, true, 0)]
    [InlineData(StopPhase.Delivering, true, 0)]
    public async Task MonitorCheck_ResendsOnlyAShutdownThatAStopAlreadyStarted(StopPhase phase, bool acknowledged, int shutdowns)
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
                Running = true,
                CurrentMissionSessionId = "sess-1",
                StopPhase = phase,
                StopRequestedAt = phase == StopPhase.None ? null : DateTime.UtcNow,
                StopPhaseEnteredAt = acknowledged ? DateTime.UtcNow : null
            }
        };
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(server);

        await _sut.CheckServer(server);

        _handler.RequestCount.Should().Be(shutdowns);
        server.Status.StopPhase.Should().Be(phase);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }
}
