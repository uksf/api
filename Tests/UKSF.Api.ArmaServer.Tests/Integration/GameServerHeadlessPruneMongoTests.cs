using System;
using System.Collections.Generic;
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

    [Fact]
    public async Task Monitor_PrunesHeadlessClientWhenThePidWasReused()
    {
        var process = Process.GetCurrentProcess();
        var started = OwnedProcesses.StartTimeOf(process)!.Value;
        var reused = new TrackedProcess(process.Id, started.AddMinutes(-10));
        var context = CreateContext();
        var server = Server(process.Id, started, [reused], 2513);
        await context.Add(server);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var manager = CreateManager(context, processes.Object, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        manager.EnsureMonitorRunning();
        var stored = await WaitUntil(server.Id, clients => clients.Count == 0);

        stored.HeadlessClients.Should().BeEmpty();
        await StopMonitor(server.Id);
    }

    [Fact]
    public async Task Monitor_KeepsHeadlessClientWhenStartTimeCannotBeRead()
    {
        var serverProcess = Process.GetCurrentProcess();
        var serverStarted = OwnedProcesses.ReadStartTime(serverProcess)!.Value;
        using var headlessProcess = OtherLiveProcess();
        var recorded = OwnedProcesses.ReadStartTime(headlessProcess)!.Value;
        var headless = new TrackedProcess(headlessProcess.Id, recorded);
        var context = CreateContext();
        var server = Server(serverProcess.Id, serverStarted, [headless], 2514);
        await context.Add(server);
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(serverProcess.Id)).Returns(serverProcess);
        processes.Setup(x => x.FindProcessById(headlessProcess.Id)).Returns(headlessProcess);
        OwnedProcesses.StartTimeReader.Value = process => process.Id == headlessProcess.Id ? null : OwnedProcesses.ReadStartTime(process);
        var manager = CreateManager(context, processes.Object, Mock.Of<IHttpClientFactory>(), skipStatusPoll: true);

        try
        {
            manager.EnsureMonitorRunning();
            var stored = await WaitUntil(server.Id, clients => clients.Count == 0, TimeSpan.FromSeconds(5));

            stored.HeadlessClients.Should().Equal(headless);
        }
        finally
        {
            OwnedProcesses.StartTimeReader.Value = null;
            await StopMonitor(server.Id);
        }
    }

    private static Process OtherLiveProcess()
    {
        Process chosen = null;
        foreach (var candidate in Process.GetProcesses())
        {
            if (chosen is not null || candidate.Id == Environment.ProcessId)
            {
                candidate.Dispose();
                continue;
            }

            try
            {
                if (!candidate.HasExited && OwnedProcesses.ReadStartTime(candidate) is not null)
                {
                    chosen = candidate;
                    continue;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }

            candidate.Dispose();
        }

        return chosen ?? throw new InvalidOperationException("No other live process");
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

    private async Task<DomainGameServer> WaitUntil(string id, Func<List<TrackedProcess>, bool> done, TimeSpan? limit = null)
    {
        var deadline = DateTime.UtcNow.Add(limit ?? TimeSpan.FromSeconds(5));
        DomainGameServer stored = null;
        while (DateTime.UtcNow < deadline)
        {
            stored = await Stored.Find(x => x.Id == id).SingleAsync();
            if (done(stored.HeadlessClients))
            {
                return stored;
            }

            await Task.Delay(50);
        }

        return stored;
    }

    private async Task StopMonitor(string id)
    {
        await Stored.UpdateOneAsync(x => x.Id == id, Builders<DomainGameServer>.Update.Set(x => x.ProcessId, (int?)null));
        await Task.Delay(2500);
    }
}
