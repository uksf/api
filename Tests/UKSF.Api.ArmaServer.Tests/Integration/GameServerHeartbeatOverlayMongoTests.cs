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

public sealed class GameServerHeartbeatOverlayMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task MapOnlyHeartbeat_ThenPollWithPlayers_StoresThePollPlayers()
    {
        var process = Process.GetCurrentProcess();
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2410,
            ProcessId = process.Id,
            ProcessStartedAt = OwnedProcesses.StartTimeOf(process),
            Status = new GameServerStatus { Running = true, Players = [] }
        };
        await context.Add(server);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new PollHandler(_ => Task.FromResult(Ok("[[\"players\",[\"Ada\"]]]"))), disposeHandler: false));
        var manager = CreateManager(context, processes.Object, http.Object, skipStatusPoll: false);

        await manager.HandleServerStatusAsync(2410, new Dictionary<string, object> { ["map"] = "Altis" });
        await manager.GetAllServerStatusesAsync();

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Status.Map.Should().Be("Altis");
        stored.Status.Players.Should().Equal("Ada");
    }

    [Fact]
    public async Task EmptyPlayerHeartbeat_ThenPollWithPlayers_KeepsTheObservedEmptyList()
    {
        var process = Process.GetCurrentProcess();
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2411,
            ProcessId = process.Id,
            ProcessStartedAt = OwnedProcesses.StartTimeOf(process),
            Status = new GameServerStatus { Running = true, Players = ["Bea"] }
        };
        await context.Add(server);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new PollHandler(_ => Task.FromResult(Ok("[[\"players\",[\"Ada\"]]]"))), disposeHandler: false));
        var manager = CreateManager(context, processes.Object, http.Object, skipStatusPoll: false);

        await manager.HandleServerStatusAsync(2411, new Dictionary<string, object> { ["players"] = new List<object>() });
        await manager.GetAllServerStatusesAsync();

        var stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
        stored.Status.Players.Should().BeEmpty();
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
}
