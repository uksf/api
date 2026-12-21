using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaMissions.Models;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerLaunchServiceTests
{
    private readonly Mock<IGameServersService> _mockServers = new();
    private readonly Mock<IMissionsService> _mockMissions = new();
    private readonly Mock<IGameServerProcessManager> _mockProcess = new();
    private readonly Mock<IGameServerHelpers> _mockHelpers = new();
    private readonly Mock<IHttpContextService> _http = new();
    private readonly GameServerLaunchService _service;

    public GameServerLaunchServiceTests()
    {
        _service = new GameServerLaunchService(_mockServers.Object, _mockMissions.Object, _mockProcess.Object, _mockHelpers.Object, _http.Object);
    }

    [Fact]
    public async Task Throws_bad_request_when_server_missing()
    {
        var act = () => _service.LaunchAsync("missing", "m.Altis.pbo", "user1");

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task Throws_when_server_already_running()
    {
        DomainGameServer server = new() { Id = "s1", Status = new GameServerStatus { Running = true } };
        _mockServers.Setup(x => x.GetServer("s1")).Returns(server);

        var act = () => _service.LaunchAsync("s1", "m.Altis.pbo", "user1");

        await act.Should().ThrowAsync<BadRequestException>();
    }

    [Fact]
    public async Task Patches_and_launches_on_happy_path()
    {
        DomainGameServer server = new()
        {
            Id = "s1",
            Port = 2302,
            Status = new GameServerStatus()
        };
        _mockServers.Setup(x => x.GetServer("s1")).Returns(server);
        _mockServers.Setup(x => x.GetServers()).Returns([server]);
        _mockHelpers.Setup(x => x.IsMainOpTime()).Returns(false);
        _mockMissions.Setup(x => x.PatchMissionFile("m.Altis.pbo"))
        .ReturnsAsync(
            new MissionPatchingResult
            {
                Success = true,
                PlayerCount = 42,
                Reports = []
            }
        );

        var reports = await _service.LaunchAsync("s1", "m.Altis.pbo", "user1");

        reports.Should().BeEmpty();
        _mockProcess.Verify(x => x.LaunchServerAsync(server, "m.Altis.pbo", "user1", 42), Times.Once);
    }

    [Fact]
    public async Task A_non_admin_cannot_launch_while_control_is_disabled()
    {
        _mockServers.Setup(x => x.GetDisabledState()).Returns(true);

        var act = () => _service.LaunchAsync("s1", "m.pbo", "user1");

        await act.Should().ThrowAsync<AccessDeniedException>();
        _mockProcess.Verify(x => x.LaunchServerAsync(It.IsAny<DomainGameServer>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task An_admin_can_launch_while_control_is_disabled()
    {
        DomainGameServer server = new()
        {
            Id = "s1",
            Port = 2302,
            Status = new GameServerStatus()
        };
        _mockServers.Setup(x => x.GetDisabledState()).Returns(true);
        _mockServers.Setup(x => x.GetServer("s1")).Returns(server);
        _mockServers.Setup(x => x.GetServers()).Returns([server]);
        _http.Setup(x => x.UserHasPermission(Permissions.Admin)).Returns(true);
        _mockHelpers.Setup(x => x.IsMainOpTime()).Returns(false);
        _mockMissions.Setup(x => x.PatchMissionFile("m.Altis.pbo"))
        .ReturnsAsync(
            new MissionPatchingResult
            {
                Success = true,
                PlayerCount = 42,
                Reports = []
            }
        );

        await _service.LaunchAsync("s1", "m.Altis.pbo", "admin");

        _mockProcess.Verify(x => x.LaunchServerAsync(server, "m.Altis.pbo", "admin", 42), Times.Once);
    }
}
