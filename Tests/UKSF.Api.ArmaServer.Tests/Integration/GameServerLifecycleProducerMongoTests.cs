using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleProducerMongoTests : GameServerLifecycleReportHarness
{
    [Fact]
    public async Task PlayerReconnect_LeavesOnlyTheReplacementActive()
    {
        var harness = await Start();
        await harness.Handler.HandleEventAsync(Producer("run-a", 1, "2026-12-18T18:00:01.000Z", 1, "role", "server"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 2, "2026-12-18T18:00:02.000Z", 2, "role", "client"));

        await harness.Handler.HandleEventAsync(Producer("run-a", 3, "2026-12-18T18:00:03.000Z", 2, "departed", true));
        await harness.Handler.HandleEventAsync(Producer("run-a", 4, "2026-12-18T18:00:04.000Z", 3, "role", "client"));

        var producers = (await harness.Reader.ReadAsync()).Single().ReportedProducers;
        producers.Where(producer => !producer.Departed).Select(producer => $"{producer.Id}:{producer.Role}").Should().Equal("1:server", "3:client");
        producers.Where(producer => producer.Departed).Select(producer => $"{producer.Id}:{producer.Role}:{producer.Seal}").Should().Equal("2:client:");
    }

    [Fact]
    public async Task HeadlessClientKickedBeforeFreeze_IsDepartedWithItsSealOpen()
    {
        var harness = await Start();
        await harness.Handler.HandleEventAsync(Producer("run-a", 1, "2026-12-18T18:00:01.000Z", 1, "role", "server"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 2, "2026-12-18T18:00:02.000Z", 3, "role", "hc"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 3, "2026-12-18T18:00:20.000Z", 3, "departed", true));
        await harness.Handler.HandleEventAsync(Phase("run-a", 4, "2026-12-18T18:00:30.000Z", "shutdown", "freeze"));
        await harness.Handler.HandleEventAsync(Producer("run-a", 5, "2026-12-18T18:00:40.000Z", 1, "seal", "done"));

        var producers = (await harness.Reader.ReadAsync()).Single().ReportedProducers;
        producers.Select(producer => $"{producer.Id}:{producer.Role}:{producer.Seal}:{producer.Departed}").Should().Equal("1:server:done:False", "3:hc::True");
    }

    [Fact]
    public async Task DepartedHistory_IsCappedAndActiveProducersStay()
    {
        var harness = await Start();
        await harness.Handler.HandleEventAsync(Producer("run-a", 1, "2026-12-18T18:00:01.000Z", 1, "role", "server"));
        var sequence = 1;
        for (var id = 2; id <= 26; id++)
        {
            await harness.Handler.HandleEventAsync(Producer("run-a", ++sequence, "2026-12-18T18:00:02.000Z", id, "role", "client"));
            await harness.Handler.HandleEventAsync(Producer("run-a", ++sequence, "2026-12-18T18:00:03.000Z", id, "departed", true));
        }

        await harness.Handler.HandleEventAsync(Producer("run-a", ++sequence, "2026-12-18T18:00:04.000Z", 27, "role", "client"));

        var producers = (await harness.Reader.ReadAsync()).Single().ReportedProducers;
        producers.Where(producer => !producer.Departed).Select(producer => producer.Id).Should().Equal(1, 27);
        producers.Where(producer => producer.Departed).Select(producer => producer.Id).Should().Equal(Enumerable.Range(7, 20));
    }

    [Fact]
    public async Task ServerRowWrittenByTheReleasedApi_ReadsWithNoLifecycleReport()
    {
        var harness = await Start();
        await Stored.DeleteManyAsync(FilterDefinition<DomainGameServer>.Empty);
        var raw = new BsonDocument
        {
            { "_id", ObjectId.GenerateNewId() },
            { "name", "Legacy" },
            { "apiPort", 2403 },
            { "port", 2402 },
            { "order", 0 },
            { "processId", 5100 },
            { "headlessClients", new BsonArray() },
            { "mods", new BsonArray() },
            { "serverMods", new BsonArray() },
            {
                "lastSaveReport", new BsonDocument
                {
                    { "event", "shutdown_stopping" },
                    { "outcome", "delivered" },
                    { "reportedAt", new BsonDateTime(Started) }
                }
            },
            {
                "status", new BsonDocument
                {
                    { "running", true },
                    { "mission", "op.Altis" },
                    { "currentMissionSessionId", "run-legacy" }
                }
            }
        };
        await Database.GetCollection<BsonDocument>("gameServers").InsertOneAsync(raw);

        var context = CreateContext();
        var stored = context.Get().Single();
        var read = (await new GameServerLifecycleReader(context, Database).ReadAsync()).Single();

        (stored.Name, stored.ApiPort, stored.ProcessId, stored.Status.CurrentMissionSessionId).Should().Be(("Legacy", 2403, 5100, "run-legacy"));
        (read.Name, read.LastSaveReport.Outcome).Should().Be(("Legacy", "delivered"));
        read.Run.Should().BeNull();
        read.Goal.Should().BeNull();
        read.Phase.Should().BeNull();
        read.PhaseAt.Should().BeNull();
        read.Phases.Should().BeEmpty();
        read.ReportedProducers.Should().BeEmpty();
        harness.Server.Name.Should().Be("Main");
    }

    [Fact]
    public async Task ReleasedModpack_ShutdownStopping_StoresTheSaveAndNoLifecycleReport()
    {
        var harness = await Start();

        await harness.Handler.HandleEventAsync(
            new GameServerEvent
            {
                Type = "shutdown_stopping",
                ApiPort = Port,
                Data = new Dictionary<string, object> { { "saveOutcome", "delivered" } }
            }
        );

        var read = (await harness.Reader.ReadAsync()).Single();
        read.LastSaveReport.Outcome.Should().Be("delivered");
        read.Goal.Should().BeNull();
        read.Phase.Should().BeNull();
        read.ReportedProducers.Should().BeEmpty();
        LifecycleSignals.Should().Be(0);
    }
}
