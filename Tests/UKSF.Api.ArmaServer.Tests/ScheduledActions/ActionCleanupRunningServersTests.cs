using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.ScheduledActions;

public class ActionCleanupRunningServersTests
{
    private readonly Mock<IGameServerProcessManager> _processManager = new();
    private readonly Mock<IGameServersContext> _servers = new();
    private readonly List<DomainGameServer> _rows = [];
    private readonly ActionCleanupRunningServers _action;

    public ActionCleanupRunningServersTests()
    {
        _processManager.Setup(x => x.GetInstanceCount()).Returns(1);
        _servers.Setup(x => x.Get()).Returns(() => _rows);
        _servers.Setup(x => x.GetSingle(It.IsAny<string>())).Returns<string>(id => _rows.FirstOrDefault(server => server.Id == id));
        _action = new ActionCleanupRunningServers(
            Mock.Of<ISchedulerService>(),
            Mock.Of<IVariablesService>(),
            Mock.Of<IClock>(),
            Mock.Of<IUksfLogger>(),
            _processManager.Object,
            _servers.Object
        );
    }

    [Theory]
    [InlineData(StopPhase.Ending)]
    [InlineData(StopPhase.Saving)]
    [InlineData(StopPhase.Delivering)]
    [InlineData(StopPhase.Stopping)]
    public async Task Run_WhileAnotherServerIsStopping_StillStopsTheIdleServer(StopPhase phase)
    {
        var idle = new DomainGameServer
        {
            Id = "idle",
            ProcessId = 1,
            Status = new GameServerStatus { Running = true }
        };
        var stopping = new DomainGameServer
        {
            Id = "stopping",
            ProcessId = 2,
            Status = new GameServerStatus
            {
                Running = true,
                StopPhase = phase,
                StopPhaseEnteredAt = DateTime.UtcNow
            }
        };
        _rows.Add(idle);
        _rows.Add(stopping);

        await _action.Run();

        _processManager.Verify(x => x.StopIfIdleAsync(idle.Id), Times.Once);
        _processManager.Verify(x => x.StopIfIdleAsync(stopping.Id), Times.Never);
        _processManager.Verify(x => x.StopServerAsync(It.IsAny<DomainGameServer>()), Times.Never);
        _processManager.Verify(x => x.KillServerAsync(It.IsAny<DomainGameServer>()), Times.Never);
        _processManager.Verify(x => x.KillAllAsync(It.IsAny<IReadOnlyCollection<TrackedProcess>>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task Run_WithOnlyIdleUnpopulatedServers_StopsThemAndKillsNothing()
    {
        var idle = new DomainGameServer
        {
            Id = "idle",
            ProcessId = 1,
            Status = new GameServerStatus { Running = true }
        };
        _rows.Add(idle);

        await _action.Run();

        _processManager.Verify(x => x.StopIfIdleAsync(idle.Id), Times.Once);
        _processManager.Verify(x => x.StopServerAsync(It.IsAny<DomainGameServer>()), Times.Never);
        _processManager.Verify(x => x.KillServerAsync(It.IsAny<DomainGameServer>()), Times.Never);
        _processManager.Verify(x => x.KillAllAsync(It.IsAny<IReadOnlyCollection<TrackedProcess>>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task Run_WhenOneServerIsDelivering_StopsTheIdleServer()
    {
        var idle = new DomainGameServer
        {
            Id = "idle",
            Name = "Idle",
            ProcessId = 1,
            Status = new GameServerStatus { Running = true }
        };
        var delivering = new DomainGameServer
        {
            Id = "delivering",
            Name = "Stuck",
            ProcessId = 2,
            Status = new GameServerStatus
            {
                Running = true,
                StopPhase = StopPhase.Delivering,
                StopPhaseEnteredAt = DateTime.UtcNow
            }
        };
        _rows.Add(delivering);
        _rows.Add(idle);

        await _action.Run();

        _processManager.Verify(x => x.StopIfIdleAsync(idle.Id), Times.Once);
        _processManager.Verify(x => x.StopIfIdleAsync(delivering.Id), Times.Never);
        _servers.Verify(x => x.GetSingle(It.IsAny<string>()), Times.Never);
    }
}
