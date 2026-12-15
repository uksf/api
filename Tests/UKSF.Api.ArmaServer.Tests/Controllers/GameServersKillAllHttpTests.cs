using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public sealed class GameServersKillAllHttpTests : IAsyncLifetime
{
    private static readonly TrackedProcess Dedicated = new(41, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 7);
    private readonly Mock<IGameServerProcessManager> _processManager = new();
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(RoleHeaderHandler.Scheme)
               .AddScheme<AuthenticationSchemeOptions, RoleHeaderHandler>(RoleHeaderHandler.Scheme, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(_processManager.Object);
        builder.Services.AddSingleton(Mock.Of<IGameServersService>());
        builder.Services.AddSingleton(Mock.Of<IMissionsService>());
        builder.Services.AddSingleton(Mock.Of<IRptLogService>());
        builder.Services.AddSingleton(Mock.Of<IUksfLogger>());
        builder.Services.AddSingleton(Mock.Of<IHttpContextService>());
        builder.Services.AddSingleton(Mock.Of<IGameServerLaunchService>());
        builder.Services.AddSingleton(Mock.Of<IMissionFileAoService>());
        builder.Services.AddControllers().AddApplicationPart(typeof(GameServersController).Assembly);
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
        _processManager.Setup(x => x.KillAllTargets()).Returns([Dedicated]);
    }

    private HttpRequestMessage Request(HttpMethod method, string roles, object body = null)
    {
        var request = new HttpRequestMessage(method, "/gameservers/killall");
        request.Headers.Add(RoleHeaderHandler.Header, roles);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    [Theory]
    [InlineData("")]
    [InlineData("SERVERS")]
    [InlineData("SERVERS,NCO,COMMAND")]
    public async Task WithoutSuperadmin_BothKillAllRoutesAreForbidden(string roles)
    {
        (await _client.SendAsync(Request(HttpMethod.Get, roles))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await _client.SendAsync(Request(HttpMethod.Post, roles, new[] { Dedicated }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        _processManager.Verify(x => x.KillAllTargets(), Times.Never);
        _processManager.Verify(x => x.KillAllAsync(It.IsAny<IReadOnlyCollection<TrackedProcess>>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task Superadmin_ReadsTheLiveSetAndKillsOnlyWithThatConfirmation()
    {
        var targets = await _client.SendAsync(Request(HttpMethod.Get, "SERVERS,SUPERADMIN"));
        targets.StatusCode.Should().Be(HttpStatusCode.OK);
        var confirmed = await targets.Content.ReadFromJsonAsync<List<TrackedProcess>>();
        confirmed.Should().Equal(Dedicated);

        var killed = await _client.SendAsync(Request(HttpMethod.Post, "SERVERS,SUPERADMIN", confirmed));

        killed.StatusCode.Should().Be(HttpStatusCode.OK);
        _processManager.Verify(
            x => x.KillAllAsync(It.Is<IReadOnlyCollection<TrackedProcess>>(set => set.SequenceEqual(new[] { Dedicated })), false),
            Times.Once
        );
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private sealed class RoleHeaderHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string Scheme = "RoleHeader";
        public const string Header = "Test-Roles";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var roles = Request.Headers[Header].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "tester"), .. roles.Select(role => new Claim(ClaimTypes.Role, role))], Scheme);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
        }
    }
}
