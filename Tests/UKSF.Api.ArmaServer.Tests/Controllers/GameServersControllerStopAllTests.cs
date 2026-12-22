using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public class GameServersControllerStopAllTests
{
    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerProcessManager> _processes = new();
    private readonly Mock<IUksfLogger> _logger = new();
    private readonly Mock<IHttpContextService> _http = new();
    private readonly GameServersController _sut;

    public GameServersControllerStopAllTests()
    {
        _sut = new GameServersController(
            _servers.Object,
            _processes.Object,
            Mock.Of<IMissionsService>(),
            Mock.Of<IRptLogService>(),
            _logger.Object,
            _http.Object,
            Mock.Of<IGameServerLaunchService>(),
            Mock.Of<IMissionFileAoService>()
        );
        _sut.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    [Fact]
    public async Task ALoadedServerIsStoppedAndAnIdleServerIsOmitted()
    {
        var loaded = Server("s1", "Main", Loaded());
        var idle = Server("s2", "Idle", new GameServerStatus());
        _servers.Setup(x => x.GetServers()).Returns([loaded, idle]);
        _processes.Setup(x => x.TryStopServerAsync(loaded)).ReturnsAsync((string)null);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s1", "Main"));
        result.NotStopped.Should().BeEmpty();
        _processes.Verify(x => x.TryStopServerAsync(loaded), Times.Once);
        _processes.Verify(x => x.TryStopServerAsync(idle), Times.Never);
        _logger.Verify(x => x.LogAudit("Game server stop requested for 'Main'", null), Times.Once);
    }

    [Fact]
    public async Task LaunchInProgressIsNamedAndDoesNotBlockTheNextServer()
    {
        var launching = Server("s1", "Training", new GameServerStatus { Launching = true });
        var loaded = Server("s2", "Main", Loaded());
        _servers.Setup(x => x.GetServers()).Returns([launching, loaded]);
        _processes.Setup(x => x.TryStopServerAsync(loaded)).ReturnsAsync((string)null);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Main"));
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "Training", "launch in progress"));
        _processes.Verify(x => x.TryStopServerAsync(launching), Times.Never);
    }

    [Fact]
    public async Task AlreadyStoppingIsNamedAndDoesNotStopAgain()
    {
        var stopping = Server(
            "s1",
            "Main",
            new GameServerStatus
            {
                Running = true,
                CurrentMissionSessionId = "session",
                StopPhase = StopPhase.Saving,
                StopPhaseEnteredAt = DateTime.UtcNow
            }
        );
        _servers.Setup(x => x.GetServers()).Returns([stopping]);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().BeEmpty();
        result.NotStopped.Should()
              .Equal(new GameServerStopAllRefused("s1", "Main", "Server is already stopping. A second stop would interrupt the shutdown in progress"));
        _processes.Verify(x => x.TryStopServerAsync(It.IsAny<DomainGameServer>()), Times.Never);
    }

    [Fact]
    public async Task AnUnacknowledgedEndingStopIsRetried()
    {
        var ending = Server(
            "s1",
            "Main",
            new GameServerStatus
            {
                Running = true,
                CurrentMissionSessionId = "session",
                StopPhase = StopPhase.Ending
            }
        );
        _servers.Setup(x => x.GetServers()).Returns([ending]);
        _processes.Setup(x => x.TryStopServerAsync(ending)).ReturnsAsync((string)null);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s1", "Main"));
        result.NotStopped.Should().BeEmpty();
    }

    [Fact]
    public async Task NoMissionLoadedIsNamedAndDoesNotBlockTheNextServer()
    {
        var empty = Server("s1", "Empty", new GameServerStatus { Running = true });
        var loaded = Server("s2", "Main", Loaded());
        _servers.Setup(x => x.GetServers()).Returns([empty, loaded]);
        _processes.Setup(x => x.TryStopServerAsync(loaded)).ReturnsAsync((string)null);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Main"));
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "Empty", "no mission is loaded"));
        _processes.Verify(x => x.TryStopServerAsync(empty), Times.Never);
    }

    [Fact]
    public async Task UnreadableStatusIsNamedAndDoesNotBlockTheNextServer()
    {
        var broken = Server("s1", "Broken", null);
        var loaded = Server("s2", "Main", Loaded());
        _servers.Setup(x => x.GetServers()).Returns([broken, loaded]);
        _processes.Setup(x => x.TryStopServerAsync(loaded)).ReturnsAsync((string)null);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Main"));
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "Broken", "unreadable status"));
        _processes.Verify(x => x.TryStopServerAsync(broken), Times.Never);
    }

    [Fact]
    public async Task AHeldServerLockIsNamedAndDoesNotBlockTheNextServer()
    {
        var locked = Server("s1", "Locked", Loaded());
        var next = Server("s2", "Next", Loaded());
        _servers.Setup(x => x.GetServers()).Returns([locked, next]);
        _processes.Setup(x => x.TryStopServerAsync(locked)).ReturnsAsync("server lock is held");
        _processes.Setup(x => x.TryStopServerAsync(next)).ReturnsAsync((string)null);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Next"));
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "Locked", "server lock is held"));
        _processes.Verify(x => x.TryStopServerAsync(next), Times.Once);
    }

    [Fact]
    public async Task AFailureIsNamedAndDoesNotBlockTheNextServer()
    {
        var failed = Server("s1", "Failed", Loaded());
        var next = Server("s2", "Next", Loaded());
        _servers.Setup(x => x.GetServers()).Returns([failed, next]);
        _processes.Setup(x => x.TryStopServerAsync(failed)).ThrowsAsync(new InvalidOperationException("failure"));
        _processes.Setup(x => x.TryStopServerAsync(next)).ReturnsAsync((string)null);

        var result = await _sut.StopAllServers();

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Next"));
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "Failed", "failure"));
        _logger.Verify(x => x.LogError("Failed to stop game server 'Failed': failure", It.IsAny<Exception>()), Times.Once);
    }

    [Fact]
    public async Task ANameCheckBodyDoesNotStopServers()
    {
        var bytes = Encoding.UTF8.GetBytes("{\"name\":\"stopall\"}");
        _sut.ControllerContext.HttpContext.Request.Body = new System.IO.MemoryStream(bytes);
        _sut.ControllerContext.HttpContext.Request.ContentLength = bytes.Length;
        _servers.Setup(x => x.GetServers()).Returns([Server("s1", "Main", Loaded())]);

        var act = () => _sut.StopAllServers();

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("stopall is a reserved server name");
        _processes.Verify(x => x.TryStopServerAsync(It.IsAny<DomainGameServer>()), Times.Never);
    }

    [Fact]
    public async Task DisabledControlRefusesTheWholeRequest()
    {
        _servers.Setup(x => x.GetDisabledState()).Returns(true);
        _http.Setup(x => x.UserHasPermission(Permissions.Admin)).Returns(false);

        var act = () => _sut.StopAllServers();

        await act.Should().ThrowAsync<AccessDeniedException>().WithMessage("Server control has been disabled by an admin");
        _processes.Verify(x => x.TryStopServerAsync(It.IsAny<DomainGameServer>()), Times.Never);
    }

    [Fact]
    public void StopAllKeepsTheNameCheckRouteAndTheOperatorPermission()
    {
        typeof(GameServersController).GetMethod(nameof(GameServersController.CheckGameServers))!.GetCustomAttribute<HttpPostAttribute>()!.Template.Should()
                                     .Be("{check}");
        var method = typeof(GameServersController).GetMethod(nameof(GameServersController.StopAllServers));
        method!.GetCustomAttribute<HttpPostAttribute>()!.Template.Should().Be("stopall");
        method.GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<PermissionsAttribute>().Should().BeNull();
        typeof(GameServersController).GetCustomAttribute<PermissionsAttribute>()!.Roles.Should().Be("NCO,SERVERS,COMMAND");
    }

    [Fact]
    public void StopAllRejectsTheReservedName()
    {
        var act = () => _sut.NameTaken("stopall");

        act.Should().Throw<BadRequestException>().WithMessage("stopall is a reserved server name");
    }

    private static DomainGameServer Server(string id, string name, GameServerStatus status) =>
        new()
        {
            Id = id,
            Name = name,
            Status = status
        };

    private static GameServerStatus Loaded() => new() { Running = true, CurrentMissionSessionId = "session" };
}
