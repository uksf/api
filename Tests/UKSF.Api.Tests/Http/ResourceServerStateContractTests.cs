using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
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

public sealed class ResourceServerStateContractTests : IAsyncLifetime
{
    private static readonly DateTime Start = new(DateTime.UtcNow.AddHours(-6).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
    private readonly Mock<IResourceMonitor> _monitor = new();
    private ApiHost _host;
    private ResourceStore _store;

    public async Task InitializeAsync()
    {
        _monitor.Setup(x => x.Storing).Returns(true);
        _monitor.Setup(x => x.Recent()).Returns([]);
        _host = await ApiHost.Start(services =>
            {
                services.AddSingleton(_monitor.Object);
                services.AddSingleton<IResourceStore, ResourceStore>();
                services.AddSingleton<IResourceRunSummaryStore, ResourceRunSummaryStore>();
                services.AddSingleton<IGameServersContext, GameServersContext>();
                services.AddSingleton<IResourceServerState, ResourceServerState>();
            }
        );
        _store = new ResourceStore(_host.Database);
        await _store.EnsureCollectionsAsync(CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task A_session_that_started_more_than_a_day_before_the_run_and_overlaps_it_names_the_run()
    {
        await _store.SaveRunAsync(Run(Start, Start.AddMinutes(30)), CancellationToken.None);
        await InsertSessions(Session("long", "Persistent", Start.AddDays(-2), Start.AddHours(1)));

        var summaries = await Summaries();

        summaries.Single().GetProperty("mission").GetString().Should().Be("Persistent");
    }

    [Fact]
    public async Task An_abandoned_open_session_does_not_name_a_later_run()
    {
        await _store.SaveRunAsync(Run(Start, Start.AddMinutes(30)), CancellationToken.None);
        var abandoned = Session("abandoned", "Abandoned", Start.AddDays(-1), null);
        abandoned.LastBatchReceived = Start.AddDays(-1).AddHours(1);
        await InsertSessions(abandoned);

        var summaries = await Summaries();

        summaries.Single().GetProperty("mission").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Summary_reads_the_run_list_once_and_the_selected_run_keeps_its_mission()
    {
        await _store.SaveRunAsync(Run(Start, Start.AddMinutes(30)), CancellationToken.None);
        await _store.SaveRunAsync(Run(Start.AddHours(1), Start.AddHours(1).AddMinutes(30)), CancellationToken.None);
        await InsertSessions(Session("newer", "Iron Wake", Start.AddHours(1).AddMinutes(5), Start.AddHours(1).AddMinutes(25)));
        _host.ClearCommands();

        var summaries = await Summaries("?limit=1");

        _host.CommandCount("find", "resourceRuns").Should().Be(1);
        summaries.Single().GetProperty("mission").GetString().Should().Be("Iron Wake");
    }

    [Fact]
    public async Task A_running_server_pointing_at_an_ended_session_keeps_status_fields_without_session_fields()
    {
        await InsertServers(Server("Main", "status mission", 90, "ended"));
        await InsertSessions(Session("ended", "Iron Wake", Start, Start.AddHours(1), [40, 41], "Jarvis"));

        var running = (await Live()).Single();

        running.GetProperty("name").GetString().Should().Be("Main");
        running.GetProperty("aiCount").GetInt32().Should().Be(90);
        running.GetProperty("mission").GetString().Should().Be("status mission");
        running.GetProperty("fps").ValueKind.Should().Be(JsonValueKind.Null);
        running.GetProperty("startedAt").ValueKind.Should().Be(JsonValueKind.Null);
        running.GetProperty("headless").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Two_running_servers_share_one_session_query_and_each_gets_its_own_fps()
    {
        await InsertServers(Server("Main", null, 10, "main-session"), Server("Training", null, 20, "training-session"));
        await InsertSessions(Session("main-session", "Iron Wake", Start, null, [40, 41]), Session("training-session", "Range", Start, null, [55, 57]));
        _host.ClearCommands();

        var running = await Live();

        _host.CommandCount("find", "missionSessions").Should().Be(1);
        running.ToDictionary(server => server.GetProperty("name").GetString(), server => server.GetProperty("fps").GetInt32())
               .Should()
               .BeEquivalentTo(new Dictionary<string, int> { ["Main"] = 41, ["Training"] = 57 });
    }

    [Fact]
    public async Task Running_servers_without_a_session_run_no_session_query()
    {
        await InsertServers(Server("Main", "status mission", 10, null));
        _host.ClearCommands();

        var running = (await Live()).Single();

        _host.CommandCount("find", "missionSessions").Should().Be(0);
        running.GetProperty("mission").GetString().Should().Be("status mission");
    }

    private async Task<List<JsonElement>> Summaries(string query = "")
    {
        var response = await Admin().GetAsync("/resources/runs/summary" + query);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await TrainingsHost.Json(response)).EnumerateArray().ToList();
    }

    private async Task<List<JsonElement>> Live()
    {
        var response = await Admin().GetAsync("/resources/live");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await TrainingsHost.Json(response)).GetProperty("servers").EnumerateArray().ToList();
    }

    private Task InsertServers(params DomainGameServer[] servers) => _host.Database.GetCollection<DomainGameServer>("gameServers").InsertManyAsync(servers);

    private Task InsertSessions(params MissionSession[] sessions) => _host.Database.GetCollection<MissionSession>("missionSessions").InsertManyAsync(sessions);

    private HttpClient Admin() => _host.As(ObjectId.GenerateNewId().ToString(), Permissions.Member, Permissions.Admin);

    private static DomainGameServer Server(string name, string mission, int aiCount, string sessionId) =>
        new()
        {
            Name = name,
            Status = new GameServerStatus
            {
                Running = true,
                Mission = mission,
                AiCount = aiCount,
                CurrentMissionSessionId = sessionId
            }
        };

    private static MissionSession Session(string sessionId, string mission, DateTime started, DateTime? ended, int[] fps = null, string headless = null) =>
        new()
        {
            SessionId = sessionId,
            Mission = mission,
            Server = "Main",
            MissionStarted = started,
            MissionEnded = ended,
            ServerFps = fps?.ToList() ?? [],
            HeadlessClientPerformance = headless is null ? [] : [new HeadlessClientPerformance { Name = headless, Fps = [24] }]
        };

    private static ResourceRun Run(DateTime start, DateTime end) =>
        new()
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Kind = RunKinds.Op,
            RunKey = ArmaClassifier.OpRunKey,
            Label = "Op",
            Start = start,
            End = end,
            Instances = ["Main"],
            LastArma = end,
            LastSeen = end,
            ExpireAt = end.AddDays(14)
        };
}
