using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MassTransit;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Npc.Services;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleReaderMongoTests : GameServerMongoHarness
{
    private static readonly DateTime At = new(2026, 12, 17, 18, 0, 0, DateTimeKind.Utc);

    private readonly GameServersContext _context;
    private readonly GameServerLifecycleReader _reader;

    public GameServerLifecycleReaderMongoTests()
    {
        _context = CreateContext();
        _reader = new GameServerLifecycleReader(_context, Database);
    }

    private async Task<DomainGameServer> AddServer(string name, int apiPort, string sessionId = null, int order = 0)
    {
        var server = new DomainGameServer
        {
            Name = name,
            ApiPort = apiPort,
            Order = order,
            ProcessId = sessionId is null ? null : 4100,
            ProcessStartedAt = sessionId is null ? null : At,
            Status = new GameServerStatus { Running = sessionId is not null, CurrentMissionSessionId = sessionId }
        };
        await _context.Add(server);
        return server;
    }

    private Task AddSegment(string runId, int producerId, int segNo, long bytes, DateTime receivedAt) =>
        Database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = runId,
                ProducerId = producerId,
                SegNo = segNo,
                Bytes = bytes,
                Sha256 = $"{producerId}-{segNo}",
                ReceivedAt = receivedAt
            }
        );

    private Task AddToken(string runId, int producerId) =>
        Database.GetCollection<TelemetryToken>("telemetryTokens")
        .InsertOneAsync(
            new TelemetryToken
            {
                Hash = $"{runId}-{producerId}",
                RunId = runId,
                ProducerId = producerId,
                ExpiresAt = At.AddDays(31)
            }
        );

    private Task AddMissionSession(string sessionId, string server, DateTime started, DateTime? ended = null) =>
        Database.GetCollection<MissionSession>("missionSessions")
        .InsertOneAsync(
            new MissionSession
            {
                SessionId = sessionId,
                Server = server,
                Mission = $"{sessionId}.Altis",
                Map = "Altis",
                MissionStarted = started,
                MissionEnded = ended
            }
        );

    private Task AddSave(string key, int serverPort, DateTime savedAt, params string[] sessions) =>
        Database.GetCollection<DomainPersistenceSession>("persistenceSessions")
                .InsertOneAsync(
                    new DomainPersistenceSession
                    {
                        Key = key,
                        ServerPort = serverPort,
                        SavedAt = savedAt,
                        SaveId = $"save-{key}",
                        MissionSessionIds = [..sessions]
                    }
                );

    private GameServerEventHandler CreateHandler() =>
        new(
            Mock.Of<IGameServerProcessManager>(),
            _context,
            Mock.Of<IPublishEndpoint>(),
            Mock.Of<IMissionStatsService>(),
            Mock.Of<IPerformanceService>(),
            Mock.Of<IPersistenceSessionsService>(),
            Mock.Of<IUksfLogger>(),
            Mock.Of<INpcBrokerService>(),
            Mock.Of<IMissionSessionCaptureService>()
        );

    [Fact]
    public async Task Read_ListsEachProducerOfTheCurrentRunWithItsUploads()
    {
        await AddServer("Main", 2303, "run-a");
        await AddMissionSession("run-a", "Main", At);
        await AddSegment("run-a", 1, 0, 100, At.AddMinutes(1));
        await AddSegment("run-a", 1, 1, 150, At.AddMinutes(2));
        await AddSegment("run-a", 3, 0, 40, At.AddMinutes(3));
        await AddToken("run-a", 2);
        await AddToken("run-a", 3);
        await AddSegment("run-other", 1, 9, 999, At);

        var lifecycle = (await _reader.ReadAsync()).Single();

        lifecycle.Session.Should().Be(new LifecycleSession("run-a", "run-a.Altis", At, null));
        lifecycle.Producers.Should()
                 .Equal(
                     new LifecycleProducer(1, "server", false, 2, 1, 250, At.AddMinutes(2)),
                     new LifecycleProducer(2, "client", true, 0, 0, 0, null),
                     new LifecycleProducer(3, "client", true, 1, 0, 40, At.AddMinutes(3))
                 );
    }

    [Fact]
    public async Task Read_AfterTheMissionEnded_KeepsTheServersLatestSessionAndItsProducers()
    {
        var server = await AddServer("Main", 2303);
        server.ProcessId.Should().BeNull();
        await AddMissionSession("run-old", "Main", At.AddHours(-3), At.AddHours(-2));
        await AddMissionSession("run-last", "Main", At, At.AddHours(1));
        await AddMissionSession("run-elsewhere", "Training", At.AddHours(2));
        await AddSegment("run-last", 4, 7, 10, At.AddMinutes(30));

        var lifecycle = (await _reader.ReadAsync()).Single();

        lifecycle.Session.Should().Be(new LifecycleSession("run-last", "run-last.Altis", At, At.AddHours(1)));
        lifecycle.Producers.Should().Equal(new LifecycleProducer(4, "unknown", false, 1, 7, 10, At.AddMinutes(30)));
    }

    [Fact]
    public async Task Read_ReportsTheLatestSaveStoredFromThisServersPort()
    {
        await AddServer("Main", 2303, "run-a");
        await AddSave("older", 2303, At.AddHours(-1), "run-z");
        await AddSave("latest", 2303, At, "run-z", "run-a");
        await AddSave("other-server", 2403, At.AddHours(1), "run-a");

        var lifecycle = (await _reader.ReadAsync()).Single();

        lifecycle.LastSave.Should().Be(new LifecycleSave("latest", "save-latest", At, true));
    }

    [Fact]
    public async Task Read_WithNoSessionOrSave_ReturnsTheRowWithEmptyLifecycleData()
    {
        await AddServer("Idle", 2503);

        var lifecycle = (await _reader.ReadAsync()).Single();

        lifecycle.Name.Should().Be("Idle");
        lifecycle.ProcessId.Should().BeNull();
        lifecycle.Session.Should().BeNull();
        lifecycle.LastSave.Should().BeNull();
        lifecycle.Producers.Should().BeEmpty();
    }

    [Fact]
    public async Task Read_ReturnsServersInOrderWithTheirProcessState()
    {
        await AddServer("Second", 2403, "run-b", order: 1);
        await AddServer("First", 2303, order: 0);

        var lifecycles = await _reader.ReadAsync();

        lifecycles.Select(x => (x.Name, x.ProcessId, x.ProcessStartedAt, x.Status.Running))
                  .Should()
                  .Equal(("First", null, null, false), ("Second", 4100, At, true));
    }

    [Theory]
    [InlineData("delivered", "delivered")]
    [InlineData("lost", "lost")]
    [InlineData("", "none")]
    public async Task ShutdownStopping_StoresTheSaveOutcomeOnTheServerRow(string sent, string stored)
    {
        var server = await AddServer("Main", 2303, "run-a");
        var before = DateTime.UtcNow;

        await CreateHandler()
        .HandleEventAsync(
            new GameServerEvent
            {
                Type = "shutdown_stopping",
                ApiPort = 2303,
                Data = new Dictionary<string, object> { { "saveOutcome", sent } }
            }
        );

        var report = (await Stored.Find(x => x.Id == server.Id).SingleAsync()).LastSaveReport;
        (report.Event, report.Outcome).Should().Be(("shutdown_stopping", stored));
        report.ReportedAt.Should().BeOnOrAfter(before.AddMilliseconds(-1)).And.BeOnOrBefore(DateTime.UtcNow);
        (await _reader.ReadAsync()).Single().LastSaveReport.Outcome.Should().Be(stored);
    }

    [Theory]
    [InlineData(true, "saved")]
    [InlineData(false, "not saved")]
    public async Task MissionEnded_StoresWhetherTheMissionSaved(bool saved, string outcome)
    {
        var server = await AddServer("Main", 2303, "run-a");

        await CreateHandler()
        .HandleEventAsync(
            new GameServerEvent
            {
                Type = "mission_ended",
                ApiPort = 2303,
                Data = new Dictionary<string, object>
                {
                    { "sessionId", "run-a" },
                    { "duration", "60" },
                    { "saved", saved }
                }
            }
        );

        var report = (await Stored.Find(x => x.Id == server.Id).SingleAsync()).LastSaveReport;
        (report.Event, report.Outcome).Should().Be(("mission_ended", outcome));
    }

    [Fact]
    public async Task ShutdownStopping_WithoutAnOutcome_KeepsThePreviousReport()
    {
        var server = await AddServer("Main", 2303, "run-a");
        var handler = CreateHandler();
        await handler.HandleEventAsync(
            new GameServerEvent
            {
                Type = "mission_ended",
                ApiPort = 2303,
                Data = new Dictionary<string, object> { { "sessionId", "run-a" }, { "saved", true } }
            }
        );

        await handler.HandleEventAsync(
            new GameServerEvent
            {
                Type = "shutdown_stopping",
                ApiPort = 2303,
                Data = new Dictionary<string, object>()
            }
        );

        (await Stored.Find(x => x.Id == server.Id).SingleAsync()).LastSaveReport.Outcome.Should().Be("saved");
    }
}
