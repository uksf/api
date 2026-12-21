using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleReadModelMongoTests : GameServerLifecycleReportHarness
{
    [Fact]
    public async Task StopThenLateReport_LeavesGoalPhaseAndPresenceEmpty()
    {
        var harness = await Start(session: "run-a");
        await harness.Handler.HandleEventAsync(Goal("run-a", 1, "2026-12-18T18:00:01.000Z", "shutdown"));
        await harness.Handler.HandleEventAsync(Phase("run-a", 2, "2026-12-18T18:00:02.000Z", "shutdown", "drain"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 3, "2026-12-18T18:00:03.000Z", 1, "role", "server"));
        harness.Server.ProcessId = null;
        harness.Server.ProcessStartedAt = null;
        harness.Server.Status.Running = false;
        await harness.Context.Replace(harness.Server);

        await harness.Handler.HandleEventAsync(Phase("run-a", 4, "2026-12-18T18:10:00.000Z", "shutdown", "shutdown"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 5, "2026-12-18T18:10:01.000Z", 2, "role", "client"));

        var stored = await Reports().Find(x => x.ApiPort == Port).SingleAsync();
        (stored.Goal, stored.Producers.Any(producer => producer.Id == 2)).Should().Be(("shutdown", true));
        var read = (await harness.Reader.ReadAsync()).Single();
        read.Goal.Should().BeNull();
        read.Phase.Should().BeNull();
        read.ReportedProducers.Should().BeEmpty();
    }

    [Fact]
    public async Task NewProcessBeforeItsFirstReport_ShowsNoPriorLifecycle()
    {
        var harness = await Start(session: "run-old");
        await AddSession("run-old", Started.AddHours(-1));
        await harness.Handler.HandleEventAsync(Goal("run-old", 1, "2026-12-18T17:30:00.000Z", "end"));
        await harness.Handler.HandleEventAsync(Phase("run-old", 2, "2026-12-18T17:30:01.000Z", "end", "drain"));
        await harness.Handler.HandleEventAsync(Producer("run-old", 3, "2026-12-18T17:30:02.000Z", 2, "role", "client"));
        await AddToken("run-old", 2);
        await AddSegment("run-old", 2, 1, 999);
        harness.Server.ProcessId = 5200;
        harness.Server.ProcessStartedAt = new DateTime(2026, 12, 18, 18, 0, 0, DateTimeKind.Utc);
        harness.Server.Status.CurrentMissionSessionId = null;
        await harness.Context.Replace(harness.Server);

        var read = (await harness.Reader.ReadAsync()).Single();
        read.Run.Should().BeNull();
        read.Goal.Should().BeNull();
        read.Phase.Should().BeNull();
        read.Phases.Should().BeEmpty();
        read.ReportedProducers.Should().BeEmpty();
        read.Producers.Should().BeEmpty();
        read.Session.Should().BeNull();
        (await Reports().Find(x => x.ApiPort == Port).SingleAsync()).Goal.Should().Be("end");
    }

    [Fact]
    public async Task ReportAdvancesFirst_DoesNotGiveTheNewProducerTheOldTokenOrBytes()
    {
        var harness = await Start(session: "run-a");
        await AddSession("run-a", new DateTime(2026, 12, 18, 18, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 18, 18, 9, 0, DateTimeKind.Utc));
        await AddSave("save-a", new DateTime(2026, 12, 18, 18, 8, 0, DateTimeKind.Utc), "run-a");
        await AddToken("run-a", 2);
        await AddSegment("run-a", 2, 1, 999);
        await harness.Handler.HandleEventAsync(Producer("run-b", 1, "2026-12-18T18:10:00.000Z", 2, "role", "client"));

        var read = (await harness.Reader.ReadAsync()).Single();
        read.Run.Should().Be("run-b");
        read.ReportedProducers.Should().ContainSingle(producer => producer.Id == 2 && producer.Departed == false);
        read.Producers.Should().NotContain(producer => producer.ProducerId == 2 && (producer.TokenIssued || producer.Bytes == 999));
        read.Session.Should().BeNull();
        (read.LastSave.Key, read.LastSave.InSession).Should().Be(("save-a", false));
    }

    [Fact]
    public async Task SessionAdvancesFirst_DoesNotGiveTheNewProducerTheOldTokenOrBytes()
    {
        var harness = await Start(session: "run-a");
        await AddSession("run-a", new DateTime(2026, 12, 18, 18, 0, 0, DateTimeKind.Utc));
        await AddToken("run-a", 2);
        await AddSegment("run-a", 2, 1, 999);
        await harness.Handler.HandleEventAsync(Producer("run-a", 1, "2026-12-18T18:00:01.000Z", 2, "role", "client"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 2, "2026-12-18T18:00:02.000Z", 2, "seal", "done"));
        harness.Server.Status.CurrentMissionSessionId = "run-b";
        await harness.Context.Replace(harness.Server);
        await AddSession("run-b", new DateTime(2026, 12, 18, 18, 10, 0, DateTimeKind.Utc));
        await AddToken("run-b", 2);
        await AddSegment("run-b", 2, 1, 10);
        await AddSave("save-b", new DateTime(2026, 12, 18, 18, 11, 0, DateTimeKind.Utc), "run-b");

        var stored = await Reports().Find(x => x.ApiPort == Port).SingleAsync();
        stored.Run.Should().Be("run-a");
        var read = (await harness.Reader.ReadAsync()).Single();
        read.ReportedProducers.Should().BeEmpty();
        read.Run.Should().BeNull();
        read.Phases.Should().BeEmpty();
        read.Session.SessionId.Should().Be("run-b");
        (read.LastSave.Key, read.LastSave.InSession).Should().Be(("save-b", true));
        var producer = read.Producers.Should().ContainSingle(item => item.ProducerId == 2).Subject;
        (producer.TokenIssued, producer.Bytes).Should().Be((true, 10));
    }

    [Fact]
    public async Task DepartedCap_KeepsEvictedTokenAndSegmentsOutOfTheActiveList()
    {
        var harness = await Start(session: "run-a");
        await harness.Handler.HandleEventAsync(Producer("run-a", 1, "2026-12-18T18:00:01.000Z", 1, "role", "server"));
        var sequence = 1;
        for (var id = 2; id <= 26; id++)
        {
            await harness.Handler.HandleEventAsync(Producer("run-a", ++sequence, "2026-12-18T18:00:02.000Z", id, "role", "client"));
            await harness.Handler.HandleEventAsync(Producer("run-a", ++sequence, "2026-12-18T18:00:03.000Z", id, "departed", true));
        }

        await harness.Handler.HandleEventAsync(Producer("run-a", ++sequence, "2026-12-18T18:00:04.000Z", 27, "role", "client"));
        await AddToken("run-a", 2);
        await AddSegment("run-a", 3, 1, 400);

        var read = (await harness.Reader.ReadAsync()).Single();
        read.ReportedProducers.Where(producer => !producer.Departed).Select(producer => producer.Id).Should().Equal(1, 27);
        read.ReportedProducers.Count(producer => producer.Departed).Should().Be(20);
        read.ReportedProducers.Should().NotContain(producer => producer.Id == 2 || producer.Id == 3);
        read.Producers.Should().Contain(producer => producer.ProducerId == 2 && producer.TokenIssued && producer.Segments == 0 && producer.Bytes == 0);
        read.Producers.Should().Contain(producer => producer.ProducerId == 3 && producer.TokenIssued == false && producer.Bytes == 400);
    }

    private IMongoCollection<ServerLifecycleReport> Reports() => Database.GetCollection<ServerLifecycleReport>(GameServerLifecycleReports.Collection);

    private Task AddSession(string sessionId, DateTime started, DateTime? ended = null) =>
        Database.GetCollection<MissionSession>("missionSessions")
        .InsertOneAsync(
            new MissionSession
            {
                SessionId = sessionId,
                Server = "Main",
                Mission = $"{sessionId}.Altis",
                Map = "Altis",
                MissionStarted = started,
                MissionEnded = ended
            }
        );

    private Task AddSave(string key, DateTime savedAt, string sessionId) =>
        Database.GetCollection<DomainPersistenceSession>("persistenceSessions")
        .InsertOneAsync(
            new DomainPersistenceSession
            {
                Key = key,
                ServerPort = Port,
                SavedAt = savedAt,
                SaveId = $"save-{key}",
                MissionSessionIds = [sessionId]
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
                ExpiresAt = Started.AddDays(31)
            }
        );

    private Task AddSegment(string runId, int producerId, int segNo, long bytes) =>
        Database.GetCollection<TelemetryEntry>("telemetrySegments")
        .InsertOneAsync(
            new TelemetryEntry
            {
                RunId = runId,
                ProducerId = producerId,
                SegNo = segNo,
                Bytes = bytes,
                Sha256 = $"{producerId}-{segNo}",
                ReceivedAt = Started
            }
        );
}
