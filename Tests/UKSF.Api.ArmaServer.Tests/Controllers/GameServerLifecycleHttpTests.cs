using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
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
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Controllers;

public sealed class GameServerLifecycleHttpTests : IAsyncLifetime
{
    private static readonly DateTime At = new(2026, 12, 17, 18, 0, 0, DateTimeKind.Utc);
    private readonly Mock<IGameServerLifecycleReader> _reader = new();
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(RoleHeaderHandler.Scheme)
               .AddScheme<AuthenticationSchemeOptions, RoleHeaderHandler>(RoleHeaderHandler.Scheme, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(_reader.Object);
        builder.Services.AddControllers().AddApplicationPart(typeof(GameServerLifecycleController).Assembly);
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
        _reader.Setup(x => x.ReadAsync())
               .ReturnsAsync(
                   [
                       new GameServerLifecycle(
                           "server-1",
                           "Main",
                           4100,
                           At,
                           2,
                           new GameServerStatus { Running = true, StopPhase = StopPhase.Saving },
                           new SaveReport
                           {
                               Event = "shutdown_stopping",
                               Outcome = "delivered",
                               ReportedAt = At
                           },
                           new LifecycleSession("run-a", "op.Altis", At, null),
                           new LifecycleSave("campaign", "save-1", At, true),
                           [new LifecycleProducer(1, "server", false, 3, 2, 300, At)],
                           "run-a",
                           "end",
                           "capture",
                           At,
                           [new ReportedPhase("end", "capture", At)],
                           [new ReportedProducer(1, "server", "done", false), new ReportedProducer(3, "hc", "", true)]
                       )
                   ]
               );
    }

    private Task<HttpResponseMessage> Get(string roles)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/gameservers/lifecycle");
        request.Headers.Add(RoleHeaderHandler.Header, roles);
        return _client.SendAsync(request);
    }

    [Theory]
    [InlineData("")]
    [InlineData("SERVERS")]
    [InlineData("SERVERS,NCO,COMMAND")]
    public async Task WithoutAdmin_IsForbidden(string roles)
    {
        (await Get(roles)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        _reader.Verify(x => x.ReadAsync(), Times.Never);
    }

    [Fact]
    public async Task Admin_ReadsEachServersLifecycleInCamelCase()
    {
        var response = await Get("ADMIN");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var server = json.RootElement.EnumerateArray().Single();
        server.GetProperty("serverId").GetString().Should().Be("server-1");
        server.GetProperty("processId").GetInt32().Should().Be(4100);
        server.GetProperty("headlessClientProcesses").GetInt32().Should().Be(2);
        server.GetProperty("status").GetProperty("stopPhase").GetInt32().Should().Be(2);
        server.GetProperty("lastSaveReport").GetProperty("outcome").GetString().Should().Be("delivered");
        server.GetProperty("session").GetProperty("sessionId").GetString().Should().Be("run-a");
        server.GetProperty("lastSave").GetProperty("inSession").GetBoolean().Should().BeTrue();
        var producer = server.GetProperty("producers").EnumerateArray().Single();
        (producer.GetProperty("role").GetString(), producer.GetProperty("segments").GetInt32(), producer.GetProperty("bytes").GetInt64()).Should()
            .Be(("server", 3, 300L));
        server.GetProperty("goal").GetString().Should().Be("end");
        server.GetProperty("phase").GetString().Should().Be("capture");
        server.GetProperty("phases").EnumerateArray().Single().GetProperty("phase").GetString().Should().Be("capture");
        server.GetProperty("run").GetString().Should().Be("run-a");
        server.GetProperty("reportedProducers")
              .EnumerateArray()
              .Select(reported =>
                          $"{reported.GetProperty("id").GetInt32()}:{reported.GetProperty("role").GetString()}:{reported.GetProperty("seal").GetString()}:{reported.GetProperty("departed").GetBoolean()}"
              )
              .Should()
              .Equal("1:server:done:False", "3:hc::True");
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    internal sealed class RoleHeaderHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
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
