using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public sealed class GameServersStopAllHttpTests : IAsyncLifetime
{
    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerProcessManager> _processes = new();
    private GameServersHttpHost _host;

    public async Task InitializeAsync()
    {
        _host = await GameServersHttpHost.Start(_servers.Object, _processes.Object);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ADMIN")]
    [InlineData("SUPERADMIN")]
    public async Task WithoutAnOperatorRoleStopAllIsForbidden(string roles)
    {
        var response = await _host.Client.SendAsync(Request(HttpMethod.Post, roles, "/gameservers/stopall", new { confirm = true }));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _processes.Verify(x => x.StopIfMissionLoadedAsync(It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("NCO")]
    [InlineData("SERVERS")]
    [InlineData("COMMAND")]
    public async Task AnOperatorRoleCanStopAll(string role)
    {
        _servers.Setup(x => x.GetServers()).Returns([]);

        var response = await _host.Client.SendAsync(Request(HttpMethod.Post, role, "/gameservers/stopall", new { confirm = true }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("{\"stopped\":[],\"notStopped\":[]}");
    }

    [Fact]
    public async Task TheResponseNamesEachServerThatWasNotStopped()
    {
        var loaded = new DomainGameServer { Id = "s1", Name = "Main" };
        var launching = new DomainGameServer { Id = "s2", Name = "Training" };
        _servers.Setup(x => x.GetServers()).Returns([loaded, launching]);
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s1")).ReturnsAsync(GameServerStopOutcome.Sent);
        _processes.Setup(x => x.StopIfMissionLoadedAsync("s2")).ReturnsAsync(GameServerStopOutcome.NotSent("The server is still launching."));

        var response = await _host.Client.SendAsync(Request(HttpMethod.Post, "SERVERS", "/gameservers/stopall", new { confirm = true }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should()
                                                    .Be(
                                                        "{\"stopped\":[{\"id\":\"s1\",\"name\":\"Main\"}],\"notStopped\":[{\"id\":\"s2\",\"name\":\"Training\",\"reason\":\"The server is still launching.\"}]}"
                                                    );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("true")]
    [InlineData("{\"name\":\"stopall\"}")]
    [InlineData("{\"confirm\":false}")]
    [InlineData("{\"confirm\":\"true\"}")]
    [InlineData("{\"confirm\":true,\"name\":\"stopall\"}")]
    public async Task ABodyThatIsNotTheExactConfirmationIsRejectedAndDoesNotStopServers(string body)
    {
        _servers.Setup(x => x.GetServers()).Returns([new DomainGameServer { Id = "s1", Name = "Main" }]);
        var request = Request(HttpMethod.Post, "SERVERS", "/gameservers/stopall");
        request.Content = body is null ? null : new StringContent(body, Encoding.UTF8, "application/json");

        var response = await _host.Client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("stopall is a reserved server name");
        _processes.Verify(x => x.StopIfMissionLoadedAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AServerNameCheckDoesNotHitStopAll()
    {
        _servers.Setup(x => x.CheckServer("Training", (string)null)).Returns((DomainGameServer)null);

        var response = await _host.Client.SendAsync(Request(HttpMethod.Post, "SERVERS", "/gameservers/Training", new { }));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _processes.Verify(x => x.StopIfMissionLoadedAsync(It.IsAny<string>()), Times.Never);
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    private static HttpRequestMessage Request(HttpMethod method, string roles, string path, object body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(RoleHeaderHandler.Header, roles);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }
}
