using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Services;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public sealed class GameServersStopAllHttpTests : IAsyncLifetime
{
    private readonly Mock<IGameServersService> _servers = new();
    private readonly Mock<IGameServerProcessManager> _processes = new();
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(RoleHeaderHandler.SchemeName)
               .AddScheme<AuthenticationSchemeOptions, RoleHeaderHandler>(RoleHeaderHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(_servers.Object);
        builder.Services.AddSingleton(_processes.Object);
        builder.Services.AddSingleton(Mock.Of<IMissionsService>());
        builder.Services.AddSingleton(Mock.Of<IRptLogService>());
        builder.Services.AddSingleton(Mock.Of<IUksfLogger>());
        builder.Services.AddSingleton(Mock.Of<IHttpContextService>());
        builder.Services.AddSingleton(Mock.Of<IGameServerLaunchService>());
        builder.Services.AddSingleton(Mock.Of<IMissionFileAoService>());
        builder.Services.AddControllers()
               .AddJsonOptions(options => options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase)
               .AddApplicationPart(typeof(GameServersController).Assembly);
        _app = builder.Build();
        _app.Use(async (context, next) =>
            {
                try
                {
                    await next();
                }
                catch (UksfException exception)
                {
                    context.Response.StatusCode = exception.StatusCode;
                    await context.Response.WriteAsync(exception.Message);
                }
            }
        );
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    [Theory]
    [InlineData("")]
    [InlineData("ADMIN")]
    [InlineData("SUPERADMIN")]
    public async Task WithoutAnOperatorRoleStopAllIsForbidden(string roles)
    {
        var response = await _client.SendAsync(Request(HttpMethod.Post, roles, "/gameservers/stopall", new { confirm = true }));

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

        var response = await _client.SendAsync(Request(HttpMethod.Post, role, "/gameservers/stopall", new { confirm = true }));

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

        var response = await _client.SendAsync(Request(HttpMethod.Post, "SERVERS", "/gameservers/stopall", new { confirm = true }));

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

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Be("stopall is a reserved server name");
        _processes.Verify(x => x.StopIfMissionLoadedAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AServerNameCheckDoesNotHitStopAll()
    {
        _servers.Setup(x => x.CheckServer("Training", (string)null)).Returns((DomainGameServer)null);

        var response = await _client.SendAsync(Request(HttpMethod.Post, "SERVERS", "/gameservers/Training", new { }));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _processes.Verify(x => x.StopIfMissionLoadedAsync(It.IsAny<string>()), Times.Never);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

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
