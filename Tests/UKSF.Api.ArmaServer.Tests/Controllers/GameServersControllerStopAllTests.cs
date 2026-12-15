using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class GameServersControllerStopAllTests
{
    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerProcessManager> _processes = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly GameServersController _sut;

    public GameServersControllerStopAllTests()
    {
        _sut = new GameServersController(
            _servers.Object,
            _processes.Object,
            Mock.Of<IMissionsService>(),
            Mock.Of<IRptLogService>(),
            _logger.Object,
            Mock.Of<IHttpContextService>(),
            Mock.Of<IGameServerLaunchService>(),
            Mock.Of<IMissionFileAoService>()
        );
    }

    [Fact]
    public async Task StopsRunningAndLaunchingOnly()
    {
        var running = new DomainGameServer { Name = "running", Status = new GameServerStatus { Running = true } };
        var launching = new DomainGameServer { Name = "launching", Status = new GameServerStatus { Launching = true } };
        var stopping = new DomainGameServer { Name = "stopping", Status = new GameServerStatus { Running = true, StopPhase = StopPhase.Stopping } };
        var stopped = new DomainGameServer { Name = "stopped" };
        _servers.Setup(x => x.GetServers())
        .Returns(
            new List<DomainGameServer>
            {
                running,
                launching,
                stopping,
                stopped
            }
        );

        var count = await _sut.StopAllServers();

        count.Should().Be(2);
        _processes.Verify(x => x.StopServerAsync(running), Times.Once);
        _processes.Verify(x => x.StopServerAsync(launching), Times.Once);
        _processes.Verify(x => x.StopServerAsync(stopping), Times.Never);
        _processes.Verify(x => x.StopServerAsync(stopped), Times.Never);
        _processes.Verify(x => x.PushServerUpdateAsync(running), Times.Once);
        _processes.Verify(x => x.PushServerUpdateAsync(launching), Times.Once);
        _logger.Verify(x => x.LogAudit("Game server stopped 'running'"), Times.Once);
        _logger.Verify(x => x.LogAudit("Game server stopped 'launching'"), Times.Once);
    }

    [Fact]
    public async Task FailureDoesNotBlockOtherServers()
    {
        var failed = new DomainGameServer { Name = "failed", Status = new GameServerStatus { Running = true } };
        var next = new DomainGameServer { Name = "next", Status = new GameServerStatus { Running = true } };
        _servers.Setup(x => x.GetServers()).Returns(new List<DomainGameServer> { failed, next });
        _processes.Setup(x => x.StopServerAsync(failed)).ThrowsAsync(new InvalidOperationException("failure"));

        var count = await _sut.StopAllServers();

        count.Should().Be(1);
        _processes.Verify(x => x.StopServerAsync(failed), Times.Once);
        _processes.Verify(x => x.StopServerAsync(next), Times.Once);
        _logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("failed") && message.Contains("failure")), It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public void StopAllUsesControllerPermissionsWithoutSuperadminRestriction()
    {
        var method = typeof(GameServersController).GetMethod(nameof(GameServersController.StopAllServers));
        method.Should().NotBeNull();
        method!.GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<PermissionsAttribute>().Should().BeNull();
        typeof(GameServersController).GetCustomAttribute<PermissionsAttribute>().Should().NotBeNull();
    }
}
