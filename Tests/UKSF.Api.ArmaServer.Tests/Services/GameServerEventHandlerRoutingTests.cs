using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerEventHandlerRoutingTests
{
    private readonly Mock<IGameServerProcessManager> _mockProcessManager = new();
    private readonly Mock<IUksfLogger> _mockLogger = new();
    private readonly GameServerEventHandler _sut;

    public GameServerEventHandlerRoutingTests()
    {
        _sut = new GameServerEventHandler(
            _mockProcessManager.Object,
            Mock.Of<IGameServersContext>(),
            Mock.Of<IMissionStatsService>(),
            Mock.Of<IPerformanceService>(),
            Mock.Of<IPersistenceSessionsService>(),
            _mockLogger.Object,
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );
    }

    private static GameServerEvent Event(string type, int apiPort) =>
        new()
        {
            Type = type,
            ApiPort = apiPort,
            Data = new Dictionary<string, object> { { "map", "Altis" } }
        };

    [Theory]
    [InlineData("server_status", SyntheticApiPorts.GameDataExport, "HandleServerStatusAsync")]
    [InlineData("server_status", SyntheticApiPorts.DevRun, "HandleServerStatusAsync")]
    public async Task EventFromAnOrdinaryAndASyntheticApiPort_RoutesOnlyTheOrdinaryOne(string type, int syntheticPort, string handler)
    {
        await _sut.HandleEventAsync(Event(type, syntheticPort));
        await _sut.HandleEventAsync(Event(type, 2303));

        _mockProcessManager.Invocations.Select(call => (call.Method.Name, call.Arguments[0])).Should().Equal((handler, 2303));
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("shutdown_ending", SyntheticApiPorts.GameDataExport, StopPhase.Ending)]
    [InlineData("shutdown_saving", SyntheticApiPorts.DevRun, StopPhase.Saving)]
    [InlineData("shutdown_delivering", SyntheticApiPorts.GameDataExport, StopPhase.Delivering)]
    [InlineData("shutdown_stopping", SyntheticApiPorts.GameDataExport, StopPhase.Stopping)]
    public async Task ShutdownEvent_AdvancesOnlyTheOrdinaryServerToItsPhase(string type, int syntheticPort, StopPhase phase)
    {
        await _sut.HandleEventAsync(Event(type, syntheticPort));
        await _sut.HandleEventAsync(Event(type, 2303));

        _mockProcessManager.Invocations.Select(call => (call.Method.Name, call.Arguments[0], call.Arguments[1], call.Arguments[2]))
                           .Should()
                           .Equal(("AdvanceStopPhaseAsync", 2303, phase, type));
        _mockLogger.Verify(x => x.LogWarning(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("unknown_event")]
    [InlineData("mission_stats")]
    public async Task UnknownType_LogsWarning(string type)
    {
        await _sut.HandleEventAsync(Event(type, 2303));

        _mockLogger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains(type))), Times.Once);
        _mockProcessManager.Invocations.Should().BeEmpty();
    }
}
