using System;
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

public sealed class GameServerFailedPollMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task TimedOutPoll_DoesNotSetRunningOrWriteStatus()
    {
        var stored = await Poll(_ => throw new TaskCanceledException());

        stored.Status.Running.Should().BeFalse();
        stored.Status.Launching.Should().BeTrue();
        stored.Status.Players.Should().Equal("Ada");
        stored.Status.Map.Should().Be("Stratis");
    }

    [Fact]
    public async Task NonSuccessPoll_DoesNotSetRunningOrWriteStatus()
    {
        var stored = await Poll(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("down") });

        stored.Status.Running.Should().BeFalse();
        stored.Status.Launching.Should().BeTrue();
        stored.Status.Players.Should().Equal("Ada");
        stored.Status.Map.Should().Be("Stratis");
    }

    [Fact]
    public async Task BlankPoll_DoesNotSetRunningOrWriteStatus()
    {
        var stored = await Poll(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });

        stored.Status.Running.Should().BeFalse();
        stored.Status.Launching.Should().BeTrue();
        stored.Status.Players.Should().Equal("Ada");
        stored.Status.Map.Should().Be("Stratis");
    }

    [Fact]
    public async Task EmptyArrayPoll_DoesNotSetRunningOrWriteStatus()
    {
        var stored = await Poll(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") });

        stored.Status.Running.Should().BeFalse();
        stored.Status.Launching.Should().BeTrue();
        stored.Status.Players.Should().Equal("Ada");
        stored.Status.Map.Should().Be("Stratis");
    }

    private async Task<DomainGameServer> Poll(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var process = Process.GetCurrentProcess();
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2510,
            ProcessId = process.Id,
            ProcessStartedAt = OwnedProcesses.StartTimeOf(process),
            Status = new GameServerStatus
            {
                Running = false,
                Launching = true,
                Players = ["Ada"],
                Map = "Stratis"
            }
        };
        await context.Add(server);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var http = new Mock<IHttpClientFactory>();
        http.Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new PollHandler(request => Task.FromResult(respond(request))), disposeHandler: false));
        var manager = CreateManager(context, processes.Object, http.Object, skipStatusPoll: false);

        await manager.GetAllServerStatusesAsync();

        return await Stored.Find(x => x.Id == server.Id).SingleAsync();
    }
}
