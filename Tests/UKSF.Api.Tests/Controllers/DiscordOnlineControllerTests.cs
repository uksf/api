using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using UKSF.Api.Extensions;
using UKSF.Api.Integrations.Discord.Controllers;
using UKSF.Api.Integrations.Discord.Models;
using UKSF.Api.Integrations.Discord.Services;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class DiscordOnlineControllerTests : IAsyncLifetime
{
    private readonly Mock<IDiscordOnlineCountService> _online = new();
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string>
            {
                ["AppSettings:Secrets:TokenKey"] = "test-key-that-is-definitely-long-enough-for-hmac-sha-256-algorithm-minimum-128-bits!"
            }
        );
        builder.Services.AddUksfAuthentication(builder.Configuration);
        builder.Services.UseSignedFixtureRoles();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(_online.Object);
        builder.Services.AddControllers()
               .AddApplicationPart(typeof(DiscordOnlineController).Assembly)
               .AddApplicationPart(typeof(AuthProbeController).Assembly)
               .AddJsonOptions(options => { options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase; });

        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task A_signed_out_request_gets_the_online_count()
    {
        _online.Setup(x => x.Get()).Returns(new DiscordOnlineCount { Available = true, OnlineCount = 23 });

        var online = await _client.GetAsync("/discord/online");
        var denied = await _client.GetAsync("/auth-probe");

        online.StatusCode.Should().Be(HttpStatusCode.OK);
        denied.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await online.Content.ReadAsStringAsync()).Should().Be("{\"available\":true,\"onlineCount\":23}");
    }

    [Fact]
    public async Task A_signed_out_request_gets_unavailable_when_the_count_is_not_cached()
    {
        _online.Setup(x => x.Get()).Returns(new DiscordOnlineCount { Available = false, OnlineCount = null });

        var online = await _client.GetAsync("/discord/online");

        online.StatusCode.Should().Be(HttpStatusCode.OK);
        (await online.Content.ReadAsStringAsync()).Should().Be("{\"available\":false,\"onlineCount\":null}");
    }
}

[ApiController]
[Route("auth-probe")]
public class AuthProbeController : ControllerBase
{
    [HttpGet]
    [Authorize]
    public IActionResult Get()
    {
        return Ok();
    }
}
