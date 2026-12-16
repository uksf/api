using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Extensions;
using Xunit;

namespace UKSF.Api.Tests.Controllers;

public class MissionAoRoutesHttpTests : IAsyncLifetime
{
    private readonly Mock<IMissionAoService> _aoService = new();
    private readonly Mock<ITerrainGazetteer> _gazetteer = new();
    private readonly Mock<IMissionFileAoService> _fileAo = new();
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
        builder.Services.AddSingleton(_aoService.Object);
        builder.Services.AddSingleton(_gazetteer.Object);
        builder.Services.AddSingleton(_fileAo.Object);
        builder.Services.AddSingleton(new Mock<IUksfLogger>().Object);
        builder.Services.AddControllers()
               .AddApplicationPart(typeof(MissionAoController).Assembly)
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

    private static string Token(params string[] roles)
    {
        List<Claim> claims = [new(ClaimTypes.Sid, "account"), new(ClaimTypes.NameIdentifier, "account")];
        claims.AddRange(Array.ConvertAll(roles, role => new Claim(ClaimTypes.Role, role)));
        return new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(
                AuthExtensions.TokenIssuer,
                AuthExtensions.TokenAudience,
                claims,
                DateTime.UtcNow,
                DateTime.UtcNow.AddMinutes(5),
                new SigningCredentials(AuthExtensions.SecurityKey, SecurityAlgorithms.HmacSha256)
            )
        );
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, params string[] roles)
    {
        HttpRequestMessage request = new(method, path);
        if (roles.Length > 0)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(roles));
        }

        return _client.SendAsync(request);
    }

    [Theory]
    [InlineData("/campaigns/ao/backfill")]
    [InlineData("/campaigns/ao/terrains/import")]
    public async Task Admin_routes_reject_signed_out_and_non_admin_callers(string path)
    {
        var signedOut = await Send(HttpMethod.Post, path);
        var member = await Send(HttpMethod.Post, path, Permissions.Member, Permissions.Command);

        signedOut.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        member.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        _aoService.Invocations.Should().BeEmpty();
        _gazetteer.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task Backfill_is_a_dry_run_unless_the_admin_asks_to_apply()
    {
        _aoService.Setup(x => x.Backfill(It.IsAny<bool>()))
                  .Returns<bool>(dryRun => Task.FromResult(new MissionAoBackfillReport(dryRun, 9, 0, 0, 0, 0, [], [])));

        var dryRun = await Send(HttpMethod.Post, "/campaigns/ao/backfill", Permissions.Admin);
        var applied = await Send(HttpMethod.Post, "/campaigns/ao/backfill?dryRun=false", Permissions.Admin);

        dryRun.StatusCode.Should().Be(HttpStatusCode.OK);
        (await dryRun.Content.ReadAsStringAsync()).Should().StartWith("{\"dryRun\":true,\"missions\":9,");
        (await applied.Content.ReadAsStringAsync()).Should().StartWith("{\"dryRun\":false,\"missions\":9,");
        _aoService.Verify(x => x.Backfill(true), Times.Once);
        _aoService.Verify(x => x.Backfill(false), Times.Once);
    }

    [Fact]
    public async Task Terrain_import_returns_the_imported_count_to_an_admin()
    {
        _gazetteer.Setup(x => x.Import()).ReturnsAsync(42);

        var response = await Send(HttpMethod.Post, "/campaigns/ao/terrains/import", Permissions.Admin);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("42");
    }

    [Fact]
    public async Task Mission_file_response_contains_the_computed_grid_reference()
    {
        var terrain = new DomainTerrain
        {
            Name = "altis",
            WorldSize = 20480,
            Grid = new TerrainGrid(0, 20480, 100, -100, 3, 3)
        };
        var ao = MissionAoExtractor.Extract(new MissionAoInput("altis", terrain, null, "GR 010 020"), DateTime.UtcNow);
        _fileAo.Setup(x => x.ForFile("op.altis.pbo")).Returns(ao);

        var response = await Send(HttpMethod.Get, "/missions/ao/op.altis.pbo", Permissions.Member);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        json.RootElement.GetProperty("ao").GetProperty("grid").GetString().Should().Be("010 020");
    }

    [Fact]
    public async Task A_member_reads_the_ao_of_a_mission_file_and_a_signed_out_caller_is_refused()
    {
        _fileAo.Setup(x => x.ForFile("op.altis.pbo"))
        .Returns(
            new MissionAo
            {
                Name = "Altis",
                X = 15360,
                Y = 15360,
                Radius = 15360,
                Terrain = "altis",
                WorldSize = 30720,
                Source = MissionAoSource.Terrain
            }
        );

        var signedOut = await Send(HttpMethod.Get, "/missions/ao/op.altis.pbo");
        var member = await Send(HttpMethod.Get, "/missions/ao/op.altis.pbo", Permissions.Member);

        signedOut.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        member.StatusCode.Should().Be(HttpStatusCode.OK);
        (await member.Content.ReadAsStringAsync()).Should()
                                                  .Be(
                                                      "{\"fileName\":\"op.altis.pbo\",\"ao\":{\"name\":\"Altis\",\"x\":15360,\"y\":15360,\"radius\":15360,\"terrain\":\"altis\",\"grid\":null,\"worldSize\":30720,\"source\":4,\"computedAt\":\"0001-01-01T00:00:00\"}}"
                                                  );
    }
}
