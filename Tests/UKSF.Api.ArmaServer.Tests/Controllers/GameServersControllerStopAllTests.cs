using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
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
        var running = new DomainGameServer { Name = "running", Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "session" } };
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

        _processes.Setup(x => x.StopGracefullyAsync(running)).ReturnsAsync(true);
        _processes.Setup(x => x.StopGracefullyAsync(launching)).ReturnsAsync(false);

        var count = await _sut.StopAllServers();

        count.Should().Be(1);
        _processes.Verify(x => x.StopGracefullyAsync(running), Times.Once);
        _processes.Verify(x => x.StopGracefullyAsync(launching), Times.Once);
        _processes.Verify(x => x.StopGracefullyAsync(stopping), Times.Never);
        _processes.Verify(x => x.StopGracefullyAsync(stopped), Times.Never);
        _logger.Verify(x => x.LogAudit("Game server stopped 'running'"), Times.Once);
        _logger.Verify(x => x.LogAudit("Game server stopped 'launching'"), Times.Never);
    }

    [Fact]
    public async Task FailureDoesNotBlockOtherServers()
    {
        var failed = new DomainGameServer { Name = "failed", Status = new GameServerStatus { Running = true } };
        var next = new DomainGameServer { Name = "next", Status = new GameServerStatus { Running = true } };
        _servers.Setup(x => x.GetServers()).Returns(new List<DomainGameServer> { failed, next });
        _processes.Setup(x => x.StopGracefullyAsync(failed)).ThrowsAsync(new InvalidOperationException("failure"));
        _processes.Setup(x => x.StopGracefullyAsync(next)).ReturnsAsync(true);

        var count = await _sut.StopAllServers();

        count.Should().Be(1);
        _processes.Verify(x => x.StopGracefullyAsync(failed), Times.Once);
        _processes.Verify(x => x.StopGracefullyAsync(next), Times.Once);
        _logger.Verify(x => x.LogError(It.Is<string>(message => message.Contains("failed") && message.Contains("failure")), It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public void ValidationAndStopAllHaveDistinctRoutes()
    {
        typeof(GameServersController).GetMethod(nameof(GameServersController.CheckGameServers))!.GetCustomAttribute<HttpPostAttribute>()!.Template.Should()
                                     .Be("check/{check}");
        typeof(GameServersController).GetMethod(nameof(GameServersController.StopAllServers))!.GetCustomAttribute<HttpPostAttribute>()!.Template.Should()
                                     .Be("stopall");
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
