using System;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerLifecycleIdleSessionMongoTests : GameServerLifecycleReportHarness
{
    [Fact]
    public async Task IdleServer_ReadsOnlyItsNewestSession()
    {
        var harness = await Idle();
        await AddSession("old", "Main", Started.AddHours(-3), Started.AddHours(10));
        await AddSession("unset", "Main", null, Started.AddHours(11));
        await AddSession("newest", "Main", Started, Started.AddHours(-1));
        await AddSession("foreign", "Unused", Started.AddHours(5), Started.AddHours(5));
        await Profile();

        var read = (await harness.Reader.ReadAsync()).Single();

        read.Session.Should().Be(new LifecycleSession("newest", "newest.Altis", Started, null));
        (await MissionSessionsReturned()).Should().Be(1, "an idle server must not load every past session");
    }

    [Fact]
    public async Task IdleServer_BreaksAStartTieByTheLaterFirstBatch()
    {
        var harness = await Idle();
        await AddSession("later-batch", "Main", Started, Started.AddMinutes(30));
        await AddSession("earlier-batch", "Main", Started, Started.AddMinutes(1));
        await Profile();

        var read = (await harness.Reader.ReadAsync()).Single();

        read.Session.Should().Be(new LifecycleSession("later-batch", "later-batch.Altis", Started, null));
        (await MissionSessionsReturned()).Should().Be(1, "a start tie still returns one session");
    }

    [Fact]
    public async Task IdleServers_EachReadOnlyTheirOwnNewestSession()
    {
        var harness = await Idle();
        await AddServer(harness, "Training", 2403, 1);
        await AddSession("main-old", "Main", Started.AddHours(-2), Started.AddHours(-2));
        await AddSession("main-new", "Main", Started, Started);
        await AddSession("training-old", "Training", Started.AddHours(-4), Started.AddHours(-4));
        await AddSession("training-new", "Training", Started.AddHours(-3), Started.AddHours(-3));
        await AddSession("foreign", "Unused", Started.AddHours(5), Started.AddHours(5));
        await Profile();

        var read = await harness.Reader.ReadAsync();

        read.Should()
            .ContainSingle(server => server.Name == "Main")
            .Which.Session.Should()
            .Be(new LifecycleSession("main-new", "main-new.Altis", Started, null));
        read.Should()
            .ContainSingle(server => server.Name == "Training")
            .Which.Session.Should()
            .Be(new LifecycleSession("training-new", "training-new.Altis", Started.AddHours(-3), null));
        (await MissionSessionsReturned()).Should().Be(2, "each idle server returns one session, not its history");
    }

    [Fact]
    public async Task CurrentSession_ReadsThatSessionRatherThanTheNewestOtherOne()
    {
        var harness = await Start(session: "current");
        await AddSession("older", "Main", Started.AddHours(-2), Started.AddHours(-2));
        await AddSession("current", "Main", Started, Started);
        await AddSession("newer", "Main", Started.AddHours(1), Started.AddHours(1));
        await Profile();

        var read = (await harness.Reader.ReadAsync()).Single();

        read.Session.SessionId.Should().Be("current");
        (await MissionSessionsReturned()).Should().Be(1, "a current session id must not pull the server history");
    }

    private async Task<Harness> Idle()
    {
        var harness = await Start();
        harness.Server.ProcessId = null;
        harness.Server.ProcessStartedAt = null;
        harness.Server.Status = new GameServerStatus();
        await harness.Context.Replace(harness.Server);
        return harness;
    }

    private static Task AddServer(Harness harness, string name, int port, int order) =>
        harness.Context.Add(
            new DomainGameServer
            {
                Name = name,
                ApiPort = port,
                Order = order,
                Status = new GameServerStatus()
            }
        );

    private Task AddSession(string sessionId, string server, DateTime? started, DateTime firstBatch) =>
        Database.GetCollection<MissionSession>("missionSessions")
        .InsertOneAsync(
            new MissionSession
            {
                SessionId = sessionId,
                Server = server,
                Mission = $"{sessionId}.Altis",
                Map = "Altis",
                MissionStarted = started,
                FirstBatchReceived = firstBatch
            }
        );

    private Task Profile() => Database.RunCommandAsync<BsonDocument>(new BsonDocument("profile", 2));

    private async Task<int> MissionSessionsReturned()
    {
        var ops = await Database.GetCollection<BsonDocument>("system.profile").Find(FilterDefinition<BsonDocument>.Empty).ToListAsync();
        return ops.Where(op => op.TryGetValue("ns", out var ns) && ns.IsString && ns.AsString.EndsWith(".missionSessions"))
                  .Sum(op => op.TryGetValue("nreturned", out var returned) && returned.IsNumeric ? returned.ToInt32() : 0);
    }
}
