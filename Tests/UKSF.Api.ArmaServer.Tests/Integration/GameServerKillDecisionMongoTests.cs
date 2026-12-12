using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerKillDecisionMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task Stop_UsesTheMongoRowNotAnEarlierCachedRow()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Live",
            ApiPort = 2303,
            ProcessId = 4242,
            Status = new GameServerStatus { Running = false }
        };
        await context.Add(server);
        await Stored.UpdateOneAsync(
            x => x.Id == server.Id,
            Builders<DomainGameServer>.Update.Set(x => x.Status.Running, true).Set(x => x.Status.CurrentMissionSessionId, "mission-live")
        );
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.StopServerAsync(new DomainGameServer { Id = server.Id, Name = "stale" });

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Status.StopPhase.Should().Be(StopPhase.Ending);
        stored.ProcessId.Should().Be(4242);
    }

    [Fact]
    public async Task Cleanup_DoesNotKillAServerWhoseMongoRowHasPlayers()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Night",
            ProcessId = 4242,
            Status = new GameServerStatus { Running = true, Players = [] }
        };
        await context.Add(server);
        await Stored.UpdateOneAsync(x => x.Id == server.Id, Builders<DomainGameServer>.Update.Set(x => x.Status.Players, new List<string> { "Ada" }));
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);
        var cleanup = CreateCleanup(manager, context);

        await cleanup.Run();

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.ProcessId.Should().Be(4242);
        stored.Status.Players.Should().Equal("Ada");
    }
}
