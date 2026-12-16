using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using UKSF.Api.Backups.Controllers;
using UKSF.Api.Core;
using UKSF.Api.Integrations.Discord.Controllers;
using UKSF.Api.Integrations.Teamspeak.Controllers;
using UKSF.Api.Modpack.Controllers;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class AdminPageWritesHttpTests : IAsyncLifetime
{
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _host = await ApiHost.Start(services => services.AddControllers()
                                                        .AddApplicationPart(typeof(BackupsController).Assembly)
                                                        .AddApplicationPart(typeof(DiscordController).Assembly)
                                                        .AddApplicationPart(typeof(TeamspeakController).Assembly)
                                                        .AddApplicationPart(typeof(ModpackController).Assembly)
        );
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Theory]
    [InlineData("PUT", "/backups/entries")]
    [InlineData("PATCH", "/backups/entries")]
    [InlineData("DELETE", "/backups/entries/x")]
    [InlineData("POST", "/backups/run")]
    [InlineData("POST", "/discord/channelContents")]
    [InlineData("PUT", "/discord/channelContents/x")]
    [InlineData("POST", "/discord/channelContents/x/publish")]
    [InlineData("PUT", "/variables")]
    [InlineData("PATCH", "/variables")]
    [InlineData("DELETE", "/variables/x")]
    [InlineData("POST", "/variables/x")]
    [InlineData("GET", "/data/invalidate")]
    [InlineData("POST", "/modpack/gamedata/export")]
    [InlineData("GET", "/discord/updateuserroles")]
    [InlineData("DELETE", "/discord/commands/newGithubIssue")]
    [InlineData("GET", "/teamspeak/reload")]
    [InlineData("POST", "/modpack/builds/emergency-cleanup")]
    [InlineData("GET", "/servers/infrastructure/update")]
    public async Task Every_admin_page_write_is_forbidden_without_admin(string method, string path)
    {
        var caller = _host.As(
            ObjectId.GenerateNewId().ToString(),
            Permissions.Member,
            Permissions.Command,
            Permissions.Nco,
            Permissions.Recruiter,
            Permissions.RecruiterLead,
            Permissions.Personnel,
            Permissions.Servers,
            Permissions.Tester
        );

        var response = await caller.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{method} {path}");
    }
}
