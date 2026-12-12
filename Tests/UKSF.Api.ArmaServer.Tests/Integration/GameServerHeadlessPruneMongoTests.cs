using System;
using System.Diagnostics;
using System.Linq;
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

public sealed class GameServerHeadlessPruneMongoTests : GameServerMongoHarness
{
    [Fact]
    public async Task Monitor_PrunesDeadHeadlessClientsAndKeepsLiveOnes()
    {
        var process = Process.GetCurrentProcess();
        var started = OwnedProcesses.StartTimeOf(process)!.Value;
        var live = new TrackedProcess(process.Id, started);
        var dead = new TrackedProcess(424242, started);
        var context = CreateContext();
        var server = new DomainGameServer
        {
            Name = "Alpha",
            ApiPort = 2512,
            ProcessId = process.Id,
            ProcessStartedAt = started,
            HeadlessClients = [live, dead],
            Status = new GameServerStatus { Launching = true }
        };
        await context.Add(server);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var manager = CreateManager(context, processes.Object, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        manager.EnsureMonitorRunning();
        DomainGameServer stored = null;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            stored = await Stored.Find(x => x.Id == server.Id).SingleAsync();
            if (stored.HeadlessClients.Count == 1)
            {
                break;
            }

            await Task.Delay(50);
        }

        stored.HeadlessClients.Should().Equal(live);
        await Stored.UpdateOneAsync(x => x.Id == server.Id, Builders<DomainGameServer>.Update.Set(x => x.ProcessId, (int?)null));
        await Task.Delay(2500);
    }
}
