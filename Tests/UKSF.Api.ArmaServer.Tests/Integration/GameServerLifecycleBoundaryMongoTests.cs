using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Controllers;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Tests.Controllers;
using UKSF.Api.Tests.Common;
using UKSF.Api.Core;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleBoundaryMongoTests : GameServerLifecycleReportHarness
{
    private static readonly string[] LifecycleNames =
        ["run", "goal", "phase", "phaseAt", "phases", "reportedProducers", "producers", "seal", "departed", "participants"];

    [Fact]
    public async Task OrdinaryResponsesAndHubMessages_CarryNoLifecycleFields_WhileAdminReadsThem()
    {
        var harness = await Start();
        await harness.Handler.HandleEventAsync(Goal("run-a", 1, "2026-12-18T18:00:01.000Z", "shutdown"));
        await harness.Handler.HandleEventAsync(Phase("run-a", 2, "2026-12-18T18:00:02.000Z", "shutdown", "admitStop"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 3, "2026-12-18T18:00:03.000Z", 1, "role", "server"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 4, "2026-12-18T18:00:04.000Z", 1, "seal", "done"));
        await harness.Handler.HandleEventAsync(Participant("run-a", 5, "2026-12-18T18:00:05.000Z", "persistence", "shutdown", "done", "delivered"));
        (await Stored.Find(x => x.ApiPort == Port).SingleAsync()).LastSaveReport.Run.Should().Be("run-a");
        await harness.Manager.PushServerUpdateAsync(harness.Context.Get().Single());
        await harness.Manager.PushAllServersUpdateAsync();
        await using var app = await App(harness);
        var client = app.GetTestClient();

        var listed = await Send(client, HttpMethod.Get, "/gameservers", Permissions.Servers);
        var checkedServer = await Send(client, HttpMethod.Post, "/gameservers/Main", Permissions.Servers);
        var admin = await Send(client, HttpMethod.Get, "/gameservers/lifecycle", Permissions.Admin);

        Names(listed).Should().Contain("apiPort").And.NotContain(LifecycleNames);
        Names(checkedServer).Should().Contain("apiPort").And.NotContain(LifecycleNames);
        Names(JsonSerializer.Serialize(Published[^1], JsonSerializerOptions.Web)).Should().Contain("apiPort").And.NotContain(LifecycleNames);
        Names(JsonSerializer.Serialize(PublishedAll.Single(), JsonSerializerOptions.Web)).Should().Contain("apiPort").And.NotContain(LifecycleNames);
        using var json = JsonDocument.Parse(admin);
        var server = json.RootElement.EnumerateArray().Single();
        (server.GetProperty("run").GetString(), server.GetProperty("goal").GetString(), server.GetProperty("phase").GetString(),
         server.GetProperty("phaseAt").GetDateTime()).Should()
                                                     .Be(
                                                         ("run-a", "shutdown", "admitStop",
                                                          new System.DateTime(2026, 12, 18, 18, 0, 2, System.DateTimeKind.Utc))
                                                     );
        server.GetProperty("phases")
              .EnumerateArray()
              .Select(phase => $"{phase.GetProperty("goal").GetString()}:{phase.GetProperty("phase").GetString()}")
              .Should()
              .Equal("shutdown:admitStop");
        server.GetProperty("reportedProducers")
              .EnumerateArray()
              .Select(producer =>
                          $"{producer.GetProperty("id").GetInt32()}:{producer.GetProperty("role").GetString()}:{producer.GetProperty("seal").GetString()}:{producer.GetProperty("departed").GetBoolean()}"
              )
              .Should()
              .Equal("1:server:done:False");
        LifecycleSignals.Should().Be(5);
    }

    private static async Task<WebApplication> App(Harness harness)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddAuthentication(RoleHeaderHandler.SchemeName)
               .AddScheme<AuthenticationSchemeOptions, RoleHeaderHandler>(RoleHeaderHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        var servers = new Mock<IGameServersService>();
        servers.Setup(x => x.GetServers()).Returns(() => harness.Context.Get().ToList());
        servers.Setup(x => x.CheckServer("Main", It.IsAny<string>())).Returns(() => harness.Context.Get().Single());
        var logs = new Mock<IRptLogService>();
        logs.Setup(x => x.GetLogSources(It.IsAny<DomainGameServer>())).Returns([]);
        builder.Services.AddSingleton(servers.Object)
               .AddSingleton<IGameServerProcessManager>(harness.Manager)
               .AddSingleton(Mock.Of<IMissionsService>())
               .AddSingleton(logs.Object)
               .AddSingleton(Mock.Of<IUksfLogger>())
               .AddSingleton(Mock.Of<IHttpContextService>())
               .AddSingleton(Mock.Of<IGameServerLaunchService>())
               .AddSingleton(Mock.Of<IMissionFileAoService>())
               .AddSingleton<IGameServerLifecycleReader>(harness.Reader);
        builder.Services.AddControllers().AddApplicationPart(typeof(GameServersController).Assembly);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static async Task<string> Send(HttpClient client, HttpMethod method, string path, string role)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(RoleHeaderHandler.Header, role);
        if (method == HttpMethod.Post)
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, $"{method} {path} as {role}");
        return await response.Content.ReadAsStringAsync();
    }

    private static List<string> Names(string json)
    {
        using var document = JsonDocument.Parse(json);
        var names = new List<string>();
        Collect(document.RootElement, names);
        return names;
    }

    private static void Collect(JsonElement element, List<string> names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                names.Add(property.Name);
                Collect(property.Value, names);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                Collect(item, names);
            }
        }
    }
}
