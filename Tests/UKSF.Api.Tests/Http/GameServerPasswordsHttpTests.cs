using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class GameServerPasswordsHttpTests : IAsyncLifetime
{
    private const string Password = "zx-server-password";
    private const string AdminPassword = "zx-admin-password";
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services =>
            {
                var servers = services.AddMock<IGameServersService>();
                servers.Setup(x => x.GetServers()).Returns(() => [Server()]);
                servers.Setup(x => x.GetServer("s1")).Returns(() => Server());
                servers.Setup(x => x.CheckServer("Main", It.IsAny<string>())).Returns(() => Server());
                services.AddMock<IGameServerProcessManager>();
                services.AddMock<IMissionsService>();
                services.AddMock<IRptLogService>();
                services.AddMock<IGameServerLaunchService>();
                services.AddMock<IMissionFileAoService>();
            }
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    private static DomainGameServer Server()
    {
        return new DomainGameServer
        {
            Id = "s1",
            Name = "Main",
            Password = Password,
            AdminPassword = AdminPassword
        };
    }

    private HttpClient Client(params string[] roles) => _host.As(ObjectId.GenerateNewId().ToString(), roles);

    private static async Task<string> Body(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    [Theory]
    [InlineData(Permissions.Servers)]
    [InlineData(Permissions.Nco)]
    [InlineData(Permissions.Command)]
    public async Task A_non_admin_operator_never_receives_a_server_password(string role)
    {
        var list = await Body(await Client(role).GetAsync("/gameservers"));
        var check = await Body(await Client(role).PostAsJsonAsync("/gameservers/Main", new { }));

        var server = JsonDocument.Parse(list).RootElement.GetProperty("servers")[0];
        server.GetProperty("password").ValueKind.Should().Be(JsonValueKind.Null);
        server.GetProperty("adminPassword").ValueKind.Should().Be(JsonValueKind.Null);
        list.Should().NotContain(Password).And.NotContain(AdminPassword);
        check.Should().Contain("\"name\":\"Main\"").And.NotContain(Password).And.NotContain(AdminPassword);
    }

    [Theory]
    [InlineData(Permissions.Servers)]
    [InlineData(Permissions.Nco)]
    [InlineData(Permissions.Command)]
    public async Task A_non_admin_cannot_read_server_credentials_by_id(string role)
    {
        var response = await Client(role).GetAsync("/gameservers/s1");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(Password).And.NotContain(AdminPassword);
    }

    [Fact]
    public async Task An_admin_can_read_server_credentials_by_id()
    {
        var body = await Body(await Client(Permissions.Servers, Permissions.Admin).GetAsync("/gameservers/s1"));
        var server = JsonDocument.Parse(body).RootElement;
        server.GetProperty("password").GetString().Should().Be(Password);
        server.GetProperty("adminPassword").GetString().Should().Be(AdminPassword);
    }

    [Fact]
    public async Task An_admin_receives_both_passwords()
    {
        var list = await Body(await Client(Permissions.Servers, Permissions.Admin).GetAsync("/gameservers"));

        var server = JsonDocument.Parse(list).RootElement.GetProperty("servers")[0];
        server.GetProperty("password").GetString().Should().Be(Password);
        server.GetProperty("adminPassword").GetString().Should().Be(AdminPassword);
    }
}
