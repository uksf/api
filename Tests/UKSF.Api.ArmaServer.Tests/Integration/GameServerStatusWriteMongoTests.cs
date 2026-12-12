using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerStatusWriteMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task TimedOutPoll_DoesNotWriteRunningFalseOrChangePlayers()
    {
        var stored = await Poll(async _ =>
            {
                await SetPlayers("Bea");
                throw new TaskCanceledException();
            }
        );

        stored.Status.Running.Should().BeTrue();
        stored.Status.Players.Should().Equal("Bea");
    }

    [Fact]
    public async Task FailedPoll_DoesNotWriteRunningFalseOrChangePlayers()
    {
        var stored = await Poll(async _ =>
            {
                await SetPlayers("Bea");
                return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
            }
        );

        stored.Status.Running.Should().BeTrue();
        stored.Status.Players.Should().Equal("Bea");
    }

    [Fact]
    public async Task Poll_SetsObservedFieldsAndLeavesRenameAndStopPhase()
    {
        var stored = await Poll(async collectionId =>
            {
                await Stored.UpdateOneAsync(
                    x => x.Id == collectionId,
                    Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed").Set(x => x.Status.StopPhase, StopPhase.Saving)
                );
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[[\"map\",\"Altis\"],[\"players\",[\"Zoe\"]]]") };
            }
        );

        stored.Name.Should().Be("Renamed");
        stored.Status.StopPhase.Should().Be(StopPhase.Saving);
        stored.Status.Map.Should().Be("Altis");
        stored.Status.Players.Should().Equal("Zoe");
        stored.Status.Running.Should().BeTrue();
    }

    [Fact]
    public async Task Heartbeat_SetsObservedFieldsAndLeavesRenameAndSession()
    {
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2404,
            ProcessId = 1,
            Status = new GameServerStatus { Running = true, Players = ["Ada"] }
        };
        await context.Add(server);
        _ = context.GetSingle(server.Id);
        await Stored.UpdateOneAsync(
            x => x.Id == server.Id,
            Builders<DomainGameServer>.Update.Set(x => x.Name, "Renamed").Set(x => x.Status.CurrentMissionSessionId, "session-kept")
        );
        var manager = CreateManager(context, Mock.Of<IProcessUtilities>(), Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        await manager.HandleServerStatusAsync(2404, new Dictionary<string, object> { ["map"] = "Altis", ["players"] = new List<object> { "Ada" } });

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Name.Should().Be("Renamed");
        stored.Status.CurrentMissionSessionId.Should().Be("session-kept");
        stored.Status.Map.Should().Be("Altis");
    }

    private string _serverId;

    private async Task SetPlayers(string player)
    {
        await Stored.UpdateOneAsync(x => x.Id == _serverId, Builders<DomainGameServer>.Update.Set(x => x.Status.Players, new List<string> { player }));
    }

    private async Task<DomainGameServer> Poll(Func<string, Task<HttpResponseMessage>> respond)
    {
        var process = Process.GetCurrentProcess();
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2505,
            ProcessId = process.Id,
            ProcessStartedAt = OwnedProcesses.StartTimeOf(process),
            Status = new GameServerStatus { Running = true, Players = ["Ada"] }
        };
        await context.Add(server);
        _serverId = server.Id;
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(new PollHandler(_ => respond(server.Id))));
        var manager = CreateManager(context, processes.Object, http.Object, skipStatusPoll: false);

        await manager.GetAllServerStatusesAsync();

        return await Stored.Find(x => x.Id == server.Id).SingleAsync();
    }
}
