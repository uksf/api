using System.Net;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class GameServersAvailabilityHttpTests : IAsyncLifetime
{
    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerProcessManager> _processManager = new();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        var main = new DomainGameServer { Id = "s1", Name = "Main" };
        _servers.Setup(x => x.CheckServer("Training", It.IsAny<string>())).Returns((DomainGameServer)null);
        _servers.Setup(x => x.CheckServer("Training", (string)null)).Returns((DomainGameServer)null);
        _servers.Setup(x => x.CheckServer("Main", It.IsAny<string>())).Returns(main);
        _servers.Setup(x => x.CheckServer("Main", (string)null)).Returns(main);
        _servers.Setup(x => x.GetDisabledState()).Returns(true);
        _host = await ApiHost.Start(services =>
            {
                ApiHost.Replace(services, _servers.Object);
                ApiHost.Replace(services, _processManager.Object);
                ApiHost.Replace(services, new Mock<IMissionsService>().Object);
                ApiHost.Replace(services, new Mock<IRptLogService>().Object);
                ApiHost.Replace(services, new Mock<IGameServerLaunchService>().Object);
                ApiHost.Replace(services, new Mock<IMissionFileAoService>().Object);
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("killall")]
    [InlineData("disabled")]
    [InlineData("KillAll")]
    [InlineData("DISABLED")]
    public async Task A_reserved_name_is_rejected_and_does_not_change_control_state(string name)
    {
        var available = await Operator().GetAsync($"/gameservers/available?name={name}");
        var operatorPost = await Operator().PostAsJsonAsync($"/gameservers/{name}", new { name, port = 2302 });
        var adminPost = await Admin().PostAsJsonAsync($"/gameservers/{name}", new { name, port = 2302 });

        available.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        operatorPost.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        adminPost.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        _processManager.Verify(x => x.KillAllAsync(It.IsAny<System.Collections.Generic.IReadOnlyCollection<TrackedProcess>>(), It.IsAny<bool>()), Times.Never);
        _servers.Verify(x => x.SetDisabledStateAsync(It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task An_ordinary_name_uses_the_read_and_the_old_check()
    {
        (await (await Operator().GetAsync("/gameservers/available?name=Main")).Content.ReadAsStringAsync()).Should().Be("true");
        (await (await Operator().GetAsync("/gameservers/available?name=Training")).Content.ReadAsStringAsync()).Should().Be("false");
        (await Operator().PostAsJsonAsync("/gameservers/Training", new { })).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await Operator().PostAsJsonAsync("/gameservers/Main", new { })).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_non_admin_cannot_launch_while_control_is_disabled()
    {
        var response = await Operator().PostAsJsonAsync("/gameservers/s1/launch", new { missionName = "op.pbo" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private System.Net.Http.HttpClient Operator() => _host.As(MongoDB.Bson.ObjectId.GenerateNewId().ToString(), Permissions.Servers);

    private System.Net.Http.HttpClient Admin() => _host.As(MongoDB.Bson.ObjectId.GenerateNewId().ToString(), Permissions.Servers, Permissions.Admin);
}
