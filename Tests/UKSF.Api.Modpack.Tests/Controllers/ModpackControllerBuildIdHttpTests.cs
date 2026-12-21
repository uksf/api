using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using UKSF.Api.Modpack.BuildProcess;
using UKSF.Api.Modpack.Context;
using UKSF.Api.Modpack.Controllers;
using UKSF.Api.Modpack.Models;
using UKSF.Api.Modpack.Services;
using UKSF.Api.Modpack.Signalr.Clients;
using UKSF.Api.Modpack.Signalr.Hubs;
using Xunit;

namespace UKSF.Api.Modpack.Tests.Controllers;

public sealed class ModpackControllerBuildIdHttpTests : IAsyncLifetime
{
    private const string CreatedBuildId = "6761f0c2a1b2c3d4e5f60718";
    private const string ExistingBuildId = "6761f0c2a1b2c3d4e5f60001";

    private static readonly DomainModpackBuild ExistingBuild = new()
    {
        Id = ExistingBuildId,
        BuildNumber = 4,
        Version = "5.23.7",
        Environment = GameEnvironment.Development,
        Commit = new GithubCommit { Branch = "None", After = "sha" }
    };

    private readonly Mock<IBuildsService> _buildsService = new();
    private readonly Mock<IBuildsContext> _buildsContext = new();
    private readonly Mock<IGithubService> _githubService = new();
    private WebApplication _app;
    private HttpClient _client;

    public async Task InitializeAsync()
    {
        _githubService.Setup(x => x.IsReferenceValid("main")).ReturnsAsync(true);
        _githubService.Setup(x => x.GetLatestReferenceCommit("main")).ReturnsAsync(new GithubCommit { Branch = "main", After = "sha" });
        _githubService.Setup(x => x.GetReferenceVersion("main")).ReturnsAsync("5.23.7");
        _buildsContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainModpackBuild, bool>>()))
                      .Returns((Func<DomainModpackBuild, bool> predicate) => predicate(ExistingBuild) ? ExistingBuild : null);
        _buildsService.Setup(x => x.CreateDevBuild("5.23.7", It.IsAny<GithubCommit>(), It.IsAny<NewBuild>()))
                      .ReturnsAsync(new DomainModpackBuild { Id = CreatedBuildId, Environment = GameEnvironment.Development });
        _buildsService.Setup(x => x.CreateRebuild(ExistingBuild, string.Empty))
                      .ReturnsAsync(new DomainModpackBuild { Id = CreatedBuildId, Environment = GameEnvironment.Development });

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(RoleHeaderHandler.SchemeName)
               .AddScheme<AuthenticationSchemeOptions, RoleHeaderHandler>(RoleHeaderHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(_buildsService.Object);
        builder.Services.AddSingleton(_buildsContext.Object);
        builder.Services.AddSingleton(_githubService.Object);
        builder.Services.AddSingleton(Mock.Of<IReleasesContext>());
        builder.Services.AddSingleton(Mock.Of<IReleaseService>());
        builder.Services.AddSingleton(Mock.Of<IBuildQueueService>());
        builder.Services.AddSingleton(Mock.Of<IVersionService>());
        builder.Services.AddSingleton(Mock.Of<IVariablesService>());
        builder.Services.AddSingleton(Mock.Of<IHubContext<ModpackHub, IModpackClient>>());
        builder.Services.AddSingleton(Mock.Of<IHttpContextService>());
        builder.Services.AddSingleton(Mock.Of<IGitService>());
        builder.Services.AddSingleton(Mock.Of<IWorkshopModsService>());
        builder.Services.AddSingleton(Mock.Of<IUksfLogger>());
        builder.Services.AddSingleton<IModpackService, ModpackService>();
        builder.Services.AddControllers().AddApplicationPart(typeof(ModpackController).Assembly);
        _app = builder.Build();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    private async Task<string> SendAsAdmin(HttpMethod method, string path, object body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(RoleHeaderHandler.Header, Permissions.Admin);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        var response = await _client.SendAsync(request);
        var content = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        return content;
    }

    [Fact]
    public async Task NewBuild_ReturnsTheCreatedBuildId()
    {
        var content = await SendAsAdmin(HttpMethod.Post, "/modpack/newbuild", new NewBuild { Reference = "main" });

        content.Should().Be($$"""{"id":"{{CreatedBuildId}}"}""");
    }

    [Fact]
    public async Task Rebuild_ReturnsTheCreatedBuildId()
    {
        var content = await SendAsAdmin(HttpMethod.Post, $"/modpack/builds/{ExistingBuildId}/rebuild");

        content.Should().Be($$"""{"id":"{{CreatedBuildId}}"}""");
    }

    [Fact]
    public async Task GetRebuild_is_not_accepted()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/modpack/builds/{ExistingBuildId}/rebuild");
        request.Headers.Add(RoleHeaderHandler.Header, Permissions.Admin);

        var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private sealed class RoleHeaderHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "RoleHeader";
        public const string Header = "Test-Roles";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var roles = Request.Headers[Header].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "tester"), .. roles.Select(role => new Claim(ClaimTypes.Role, role))], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
