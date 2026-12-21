using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Integration;

public sealed class GameServerHeadlessPruneMongoTests : GameServerMongoHarness
{
    private static readonly DateTime Started = new(2026, 12, 1, 7, 15, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Monitor_PrunesConfirmedDeadClientAndKeepsUnreadableOne()
    {
        var serverProcess = Process.GetCurrentProcess();
        var unknown = new TrackedProcess(4242, Started);
        var dead = new TrackedProcess(4243, Started);
        var context = CreateContext();
        var server = Server(serverProcess.Id, TestProcess.StartedAt(serverProcess)!.Value, [unknown, dead], 2512);
        await context.Add(server);
        var processes = LiveServer(serverProcess);
        OwnedProcesses.SightingReader.Value = pid =>
            pid == dead.ProcessId ? new ProcessSighting(ProcessSight.Absent) : new ProcessSighting(ProcessSight.Unreadable);
        var manager = CreateManager(context, processes.Object, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        try
        {
            manager.EnsureMonitorRunning();
            var stored = await WaitUntil(server.Id, clients => clients.Count == 1 && clients[0].ProcessId == unknown.ProcessId);

            stored.HeadlessClients.Should().Equal(unknown);
            stored.ProcessId.Should().Be(serverProcess.Id);
        }
        finally
        {
            await StopMonitor(manager, server.Id);
            OwnedProcesses.SightingReader.Value = null;
        }
    }

    [Fact]
    public async Task Monitor_PrunesReusedClientAndKeepsMatchingOne()
    {
        var serverProcess = Process.GetCurrentProcess();
        var serverStarted = TestProcess.StartedAt(serverProcess)!.Value;
        var reused = new TrackedProcess(4242, Started, "boot-a", 100);
        var matching = new TrackedProcess(4243, Started, "boot-a", 200);
        var context = CreateContext();
        var server = Server(serverProcess.Id, serverStarted, [reused, matching], 2513);
        await context.Add(server);
        var processes = LiveServer(serverProcess);
        OwnedProcesses.SightingReader.Value = pid => pid switch
        {
            4242 => new ProcessSighting(ProcessSight.Present, Started, "boot-a", 999),
            4243 => new ProcessSighting(ProcessSight.Present, Started, "boot-a", 200),
            _    => new ProcessSighting(ProcessSight.Unreadable)
        };
        var manager = CreateManager(context, processes.Object, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        try
        {
            manager.EnsureMonitorRunning();
            var stored = await WaitUntil(server.Id, clients => clients.Count == 1 && clients[0].ProcessId == matching.ProcessId);

            stored.HeadlessClients.Should().Equal(matching);
            stored.ProcessId.Should().Be(serverProcess.Id);
            stored.ProcessStartedAt.Should().Be(serverStarted);
        }
        finally
        {
            await StopMonitor(manager, server.Id);
            OwnedProcesses.SightingReader.Value = null;
        }
    }

    [Fact]
    public async Task OldHeadlessRowWithoutIdentity_StillReads()
    {
        var id = ObjectId.GenerateNewId();
        await Database.GetCollection<BsonDocument>("gameServers")
        .InsertOneAsync(
            new BsonDocument
            {
                { "_id", id },
                { "name", "Old" },
                {
                    "headlessClients", new BsonArray { new BsonDocument { { "processId", 7 }, { "startedAt", Started } } }
                }
            }
        );

        var read = await Stored.Find(x => x.Id == id.ToString()).SingleAsync();

        read.HeadlessClients.Should().ContainSingle();
        read.HeadlessClients[0].ProcessId.Should().Be(7);
        read.HeadlessClients[0].StartedAt.Should().Be(Started);
        read.HeadlessClients[0].BootId.Should().BeNull();
        read.HeadlessClients[0].StartTicks.Should().BeNull();
    }

    [Fact]
    public async Task Monitor_PrunesARowThatOnlyHoldsHeadlessClients()
    {
        var unknown = new TrackedProcess(4242, Started, "boot-a", 100);
        var dead = new TrackedProcess(4243, Started, "boot-a", 200);
        var context = CreateContext();
        var server = Server(0, Started, [unknown, dead], 2514);
        server.ProcessId = null;
        server.ProcessStartedAt = null;
        await context.Add(server);
        OwnedProcesses.SightingReader.Value = pid =>
            pid == dead.ProcessId ? new ProcessSighting(ProcessSight.Absent) : new ProcessSighting(ProcessSight.Unreadable);
        var manager = CreateManager(context, new Mock<IProcessUtilities>().Object, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        try
        {
            manager.EnsureMonitorRunning();
            var stored = await WaitUntil(server.Id, clients => clients.Count == 1);

            stored.HeadlessClients.Should().Equal(unknown);
            stored.ProcessId.Should().BeNull();
        }
        finally
        {
            await Stored.UpdateOneAsync(x => x.Id == server.Id, Builders<DomainGameServer>.Update.Set(x => x.HeadlessClients, new List<TrackedProcess>()));
            await manager.MonitorTask.WaitAsync(TimeSpan.FromSeconds(8));
            OwnedProcesses.SightingReader.Value = null;
        }
    }

    private static Mock<IProcessUtilities> LiveServer(Process serverProcess)
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(serverProcess.Id)).Returns(serverProcess);
        return processes;
    }

    private static DomainGameServer Server(int processId, DateTime started, List<TrackedProcess> headlessClients, int apiPort) =>
        new()
        {
            Name = "Alpha",
            ApiPort = apiPort,
            ProcessId = processId,
            ProcessStartedAt = started,
            HeadlessClients = headlessClients,
            Status = new GameServerStatus { Launching = true }
        };

    private async Task<DomainGameServer> WaitUntil(string id, Func<List<TrackedProcess>, bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            var stored = await Stored.Find(x => x.Id == id).SingleAsync();
            if (done(stored.HeadlessClients))
            {
                return stored;
            }

            await Task.Delay(50);
        }

        var last = await Stored.Find(x => x.Id == id).SingleAsync();
        throw new TimeoutException($"prune write did not complete: [{string.Join(", ", last.HeadlessClients.Select(client => client.ProcessId))}]");
    }

    private async Task StopMonitor(GameServerProcessManager manager, string id)
    {
        await Stored.UpdateOneAsync(
            x => x.Id == id,
            Builders<DomainGameServer>.Update.Set(x => x.ProcessId, (int?)null).Set(x => x.HeadlessClients, new List<TrackedProcess>())
        );
        await manager.MonitorTask.WaitAsync(TimeSpan.FromSeconds(8));
    }
}
