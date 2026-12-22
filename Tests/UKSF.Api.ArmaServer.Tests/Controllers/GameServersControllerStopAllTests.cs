using System;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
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
    private static readonly JsonElement Confirmed = JsonSerializer.SerializeToElement(new { confirm = true });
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
        _servers.Setup(x => x.GetServers()).Returns([new DomainGameServer { Id = "s1", Name = "First" }, new DomainGameServer { Id = "s2", Name = "Second" }]);
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s2")).ReturnsAsync(GameServerStopOutcome.Sent);
    }

    [Fact]
    public async Task AServerThatIsNotRunningIsLeftOutOfBothLists()
    {
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s1")).ReturnsAsync(GameServerStopOutcome.NotRunning);

        var result = await _sut.StopAllServers(Confirmed);

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Second"));
        result.NotStopped.Should().BeEmpty();
        _logger.Verify(x => x.LogAudit("Stop requested for all game servers with a mission loaded", null), Times.Once);
        _logger.Verify(x => x.LogAudit("Game server stop requested for 'Second'", null), Times.Once);
    }

    [Fact]
    public async Task ARefusalIsNamedAndDoesNotBlockTheNextServer()
    {
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s1")).ReturnsAsync(GameServerStopOutcome.NotSent("No mission is loaded on this server."));

        var result = await _sut.StopAllServers(Confirmed);

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Second"));
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "First", "No mission is loaded on this server."));
        _logger.Verify(x => x.LogInfo("Stop all did not stop 'First': No mission is loaded on this server."), Times.Once);
    }

    [Fact]
    public async Task AnUnexpectedFailureShowsFixedTextAndLogsTheDetail()
    {
        var failure = new InvalidOperationException("mongodb://internal-host");
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s1")).ThrowsAsync(failure);

        var result = await _sut.StopAllServers(Confirmed);

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Second"));
        result.NotStopped.Should().Equal(new GameServerStopAllRefused("s1", "First", "The stop failed unexpectedly. Check the server before you try again."));
        _logger.Verify(x => x.LogError("Failed to stop game server 'First': mongodb://internal-host", failure), Times.Once);
    }

    [Fact]
    public async Task AThrowingLoggerPutsEachServerInOneListOnly()
    {
        _servers.Setup(x => x.GetServers())
                .Returns(
                    [
                        new DomainGameServer { Id = "s1", Name = "First" },
                        new DomainGameServer { Id = "s2", Name = "Second" },
                        new DomainGameServer { Id = "s3", Name = "Third" }
                    ]
                );
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s1")).ThrowsAsync(new InvalidOperationException("failure"));
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s3")).ReturnsAsync(GameServerStopOutcome.NotSent("The server is still launching."));
        _logger.Setup(x => x.LogAudit("Game server stop requested for 'Second'", null)).Throws(new InvalidOperationException("audit"));
        _logger.Setup(x => x.LogInfo(It.IsAny<string>())).Throws(new InvalidOperationException("info"));
        _logger.Setup(x => x.LogError(It.IsAny<string>(), It.IsAny<Exception>())).Throws(new InvalidOperationException("error"));

        var result = await _sut.StopAllServers(Confirmed);

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s2", "Second"));
        result.NotStopped.Should()
              .Equal(
                  new GameServerStopAllRefused("s1", "First", "The stop failed unexpectedly. Check the server before you try again."),
                  new GameServerStopAllRefused("s3", "Third", "The server is still launching.")
              );
    }

    [Fact]
    public async Task DisabledControlRefusesTheWholeRequest()
    {
        _servers.Setup(x => x.GetDisabledState()).Returns(true);
        _http.Setup(x => x.UserHasPermission(Permissions.Admin)).Returns(false);

        var act = () => _sut.StopAllServers(Confirmed);

        await act.Should().ThrowAsync<AccessDeniedException>().WithMessage("Server control has been disabled by an admin");
        _processes.Verify(x => x.StopIfMissionLoadedAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void StopAllRejectsTheReservedName()
    {
        var act = () => _sut.NameTaken("stopall");

        act.Should().Throw<BadRequestException>().WithMessage("stopall is a reserved server name");
    }
}
