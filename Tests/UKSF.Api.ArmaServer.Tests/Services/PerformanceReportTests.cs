using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Converters;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Parsing;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Context.Base;
using UKSF.Api.Core.Events;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class PerformanceReportTests
{
    private static readonly DateTime Started = new(2026, 4, 4, 18, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Reported = new(2026, 4, 4, 18, 15, 17, DateTimeKind.Utc);

    [Fact]
    public async Task Old_list_payload_stores_the_last_server_and_headless_reading_and_ignores_players()
    {
        const string sqf = "[\"performance\",[" +
                           "[\"sessionId\",\"session-1\"]," +
                           "[\"timestamp\",\"2026-04-04T18:15:17Z\"]," +
                           "[\"server\",[60,59,61]]," +
                           "[\"headlessClients\",[[[\"name\",\"HC1\"],[\"fps\",[55,56]]]]]," +
                           "[\"players\",[[[\"uid\",\"76561198000000000\"],[\"fps\",[70,72]]]]]" +
                           "]]";

        await using var harness = await Open();
        await harness.Handle(sqf);

        var session = await harness.Session();
        session.LatestServerFps.Should().Be(61);
        session.LatestHeadlessFps.Should().ContainSingle(client => client.Name == "HC1" && client.Fps == 56);
        session.LastEventReceived.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(10));
        var raw = await harness.Raw();
        raw.ToString().Should().NotContain("76561198000000000");
        raw.Contains("serverFps").Should().BeFalse();
        raw.Contains("playerPerformance").Should().BeFalse();
    }

    [Fact]
    public async Task Number_payload_stores_the_server_and_headless_readings()
    {
        const string sqf = "[\"performance\",[" +
                           "[\"sessionId\",\"session-1\"]," +
                           "[\"timestamp\",\"2026-04-04T18:15:17Z\"]," +
                           "[\"server\",48]," +
                           "[\"headlessClients\",[[[\"name\",\"HC1\"],[\"fps\",37]],[[\"name\",\"HC1\"],[\"fps\",33]],[[\"name\",\"HC2\"],[\"fps\",12]]]]" +
                           "]]";

        var session = await Store(sqf);

        session.LatestServerFps.Should().Be(48);
        session.LatestHeadlessFps.Select(client => (client.Name, client.Fps)).Should().Equal(("HC1", 33), ("HC2", 12));
    }

    [Fact]
    public async Task A_later_report_replaces_the_stored_readings()
    {
        await using var harness = await Open();
        await harness.Handle("[\"performance\",[[\"sessionId\",\"session-1\"],[\"server\",10],[\"headlessClients\",[[[\"name\",\"HC1\"],[\"fps\",20]]]]]]");
        await harness.Handle("[\"performance\",[[\"sessionId\",\"session-1\"],[\"server\",41],[\"headlessClients\",[[[\"name\",\"HC1\"],[\"fps\",37]]]]]]");

        var session = await harness.Session();
        session.LatestServerFps.Should().Be(41);
        session.LatestHeadlessFps.Should().ContainSingle(client => client.Name == "HC1" && client.Fps == 37);
    }

    [Fact]
    public async Task Heartbeat_is_stored_when_the_report_has_no_headless_client()
    {
        await using var harness = await Open();
        await harness.Service.RecordPerformanceAsync("session-1", null, [], Reported);

        var session = await harness.Session();
        session.LastEventReceived.Should().Be(Reported);
        session.LatestServerFps.Should().BeNull();
        session.LatestHeadlessFps.Should().BeEmpty();
    }

    private static async Task<MissionSession> Store(string sqf)
    {
        await using var harness = await Open();
        await harness.Handle(sqf);
        return await harness.Session();
    }

    private static async Task<ReportHarness> Open()
    {
        var runner = TestMongo.Start();
        var database = new MongoClient(runner.ConnectionString).GetDatabase($"fps-{ObjectId.GenerateNewId()}");
        var sessions = new MissionSessionsContext(new MongoCollectionFactory(database), Mock.Of<IEventBus>());
        var service = new MissionSessionService(sessions, Mock.Of<IUksfLogger>());
        await service.HandleMissionStartedAsync("session-1", "co40_op_eagle", "Altis", "Main", Started);
        var handler = new GameServerEventHandler(
            Mock.Of<IGameServerProcessManager>(),
            Mock.Of<IGameServersContext>(),
            service,
            Mock.Of<IPersistenceSessionsService>(),
            Mock.Of<IUksfLogger>(),
            Mock.Of<UKSF.Api.ArmaServer.Npc.Services.INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );
        return new ReportHarness(runner, database, service, handler);
    }

    private sealed class ReportHarness(IDisposable runner, IMongoDatabase database, MissionSessionService service, GameServerEventHandler handler)
        : IAsyncDisposable
    {
        public IMongoDatabase Database { get; } = database;
        public MissionSessionService Service { get; } = service;

        public Task Handle(string sqf) => handler.HandleEventAsync(Event(sqf));

        public Task<MissionSession> Session() => Service.GetSessionAsync("session-1");

        public Task<BsonDocument> Raw() =>
            Database.GetCollection<BsonDocument>("missionSessions").Find(document => document["sessionId"] == "session-1").SingleAsync();

        public ValueTask DisposeAsync()
        {
            runner.Dispose();
            return ValueTask.CompletedTask;
        }

        private static GameServerEvent Event(string sqf)
        {
            var parsed = (List<object>)SqfNotationParser.ParseAndNormalize(sqf);
            return new GameServerEvent
            {
                Type = (string)parsed[0],
                ApiPort = 2303,
                Data = PersistenceConversionHelpers.ToDict(parsed[1])
            };
        }
    }
}
