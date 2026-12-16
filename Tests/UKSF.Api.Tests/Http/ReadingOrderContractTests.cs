using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ResourceMonitor;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.Tests.Http;

public sealed class ReadingOrderContractTests : IAsyncLifetime
{
    private readonly Mock<IResourceMonitor> _monitor = new();
    private ApiHost _host;

    public async Task InitializeAsync()
    {
        _monitor.Setup(x => x.Supported).Returns(true);
        _monitor.Setup(x => x.Storing).Returns(true);
        _monitor.Setup(x => x.Recent()).Returns([]);
        _monitor.Setup(x => x.Latest()).Returns((ResourceSample)null);
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton(_monitor.Object);
                services.AddSingleton<IResourceStore, ResourceStore>();
                services.AddSingleton<IResourceRunSummaryStore, ResourceRunSummaryStore>();
                services.AddSingleton<IGameServersContext, GameServersContext>();
                services.AddSingleton<IResourceServerState, ResourceServerState>();
            }
        );
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_later_fps_reading_has_a_higher_revision_on_the_live_snapshot()
    {
        var server = new DomainGameServer
        {
            Name = "Main",
            Status = new GameServerStatus
            {
                Running = true,
                AiCount = 10,
                CurrentMissionSessionId = "session-order"
            }
        };
        await _host.Database.GetCollection<DomainGameServer>("gameServers").InsertOneAsync(server);
        var session = new MissionSession
        {
            SessionId = "session-order",
            Mission = "Iron Wake",
            ServerFps = [19],
            HeadlessClientPerformance = [new HeadlessClientPerformance { Name = "Jarvis", Fps = [9] }]
        };
        await _host.Database.GetCollection<MissionSession>("missionSessions").InsertOneAsync(session);

        var first = await Live();
        first.GetProperty("servers")[0].GetProperty("fps").GetInt32().Should().Be(19);
        var firstRevision = Revision(first);

        await _host.Database.GetCollection<MissionSession>("missionSessions")
                   .UpdateOneAsync(
                       Builders<MissionSession>.Filter.Eq(item => item.SessionId, "session-order"),
                       Builders<MissionSession>.Update.Set(item => item.ServerFps, [19, 41])
                                               .Set(item => item.HeadlessClientPerformance, [new HeadlessClientPerformance { Name = "Jarvis", Fps = [9, 24] }])
                   );

        var second = await Live();
        second.GetProperty("servers")[0].GetProperty("fps").GetInt32().Should().Be(41);
        second.GetProperty("servers")[0].GetProperty("headless")[0].GetProperty("fps").GetInt32().Should().Be(24);
        Revision(second).Should().BeGreaterThan(firstRevision);
    }

    private async Task<System.Text.Json.JsonElement> Live()
    {
        var response = await Admin().GetAsync("/resources/live");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static long Revision(System.Text.Json.JsonElement live)
    {
        live.TryGetProperty("serversRevision", out var revision).Should().BeTrue("the live snapshot must carry the running-server reading revision");
        return revision.GetInt64();
    }

    private HttpClient Admin() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Admin);
}
