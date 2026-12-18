using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.SignalR;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Signalr.Clients;
using UKSF.Api.ArmaServer.Signalr.Hubs;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerMonitorTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task Monitor_WhenProcessGone_ClearsStateAndPushes()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            ProcessStartedAt = HeadlessClientStart,
            HeadlessClients = [],
            Status = new GameServerStatus { Running = true }
        };
        _servers.Add(server);

        _mockProcessUtilities.Setup(x => x.FindProcessById(1234)).Returns((Process)null);
        TestProcess.Sight();

        await _sut.CheckServer(server);

        server.ProcessId.Should().BeNull();
        server.Status.Running.Should().BeFalse();
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.Is<GameServerUpdate>(u => u.Server.Id == "s1")), Times.Once);
    }

    [Fact]
    public async Task Monitor_WhenProcessGone_ClearsLifecycleAndPublishesTheEmptyRow()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            ProcessStartedAt = HeadlessClientStart,
            HeadlessClients = [],
            LifecycleGoal = "shutdown",
            LifecyclePhase = "drain",
            LifecyclePhaseAt = HeadlessClientStart,
            LifecyclePhases =
            [
                new ServerLifecyclePhase
                {
                    Goal = "shutdown",
                    Phase = "drain",
                    At = HeadlessClientStart
                }
            ],
            LifecycleProducers =
            [
                new ServerLifecycleProducer
                {
                    Id = 1,
                    Role = "server",
                    Seal = "done"
                }
            ],
            Status = new GameServerStatus { Running = true }
        };
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(1234)).Returns((Process)null);
        TestProcess.Sight();

        await _sut.CheckServer(server);

        server.LifecycleGoal.Should().BeNull();
        server.LifecyclePhase.Should().BeNull();
        server.LifecyclePhases.Should().BeEmpty();
        server.LifecycleProducers.Should().BeEmpty();
        _mockServersClient.Verify(
            x => x.ReceiveServerUpdate(It.Is<GameServerUpdate>(u => u.Server.LifecycleGoal == null && u.Server.LifecycleProducers.Count == 0)),
            Times.Once
        );
    }

    [Fact]
    public async Task Monitor_WhenNoServersAndNoOrphanedProcesses_ExitsAndPushesZeroCount()
    {
        _mockContext.Setup(x => x.Get()).Returns(() => new List<DomainGameServer>());

        _sut.EnsureMonitorRunning();
        await _sut.MonitorTask.WaitAsync(TimeSpan.FromSeconds(5));

        _mockContext.Verify(x => x.Get(), Times.Exactly(3));
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(It.IsAny<int>()), Times.Once);
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(0), Times.Once);
    }

    [Fact]
    public async Task MonitorTick_WhenEveryServerIsRunning_ReadsTwiceAndPublishesTheCountOnce()
    {
        var live = Running("s1", 7001);
        TestProcess.Sight(live.ServerProcess);
        _servers.Add(live);
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);

        var tracked = await _sut.MonitorTickAsync();

        tracked.Should().ContainSingle().Which.Id.Should().Be("s1");
        _mockContext.Verify(x => x.Get(), Times.Exactly(2));
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(It.IsAny<int>()), Times.Once);
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(1), Times.Once);
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()), Times.Never);
    }

    [Fact]
    public async Task MonitorTick_WhenSeveralServersExit_CountsOnceAfterTheTick()
    {
        _servers.AddRange([Running("s1", 7001), Running("s2", 7002), Running("s3", 7003)]);
        TestProcess.Sight();
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);

        var tracked = await _sut.MonitorTickAsync();

        tracked.Should().BeEmpty();
        _servers.Should().OnlyContain(server => server.ProcessId == null);
        _mockContext.Verify(x => x.Get(), Times.Exactly(2));
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()), Times.Exactly(3));
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(It.IsAny<int>()), Times.Once);
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(0), Times.Once);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MonitorTick_WhenAReaderRecordsZeroBeforeTheFinalRead_StillAnnouncesZero(bool orphanedHeadlessClient)
    {
        var instance = new TrackedProcess(7001, HeadlessClientStart, "test-boot", 50);
        var server = orphanedHeadlessClient
            ? new DomainGameServer
            {
                Id = "s1",
                Name = "s1",
                HeadlessClients = [instance],
                Status = new GameServerStatus()
            }
            : Running("s1", instance.ProcessId);
        _servers.Add(server);
        var live = TestProcess.Sight(instance);
        var reads = 0;
        _mockContext.Setup(x => x.Get())
                    .Returns(() =>
                        {
                            if (++reads == 4)
                            {
                                _sut.GetInstanceCount().Should().Be(0);
                            }

                            return _servers;
                        }
                    );
        var announced = new List<int>();
        _mockServersClient.Setup(x => x.ReceiveInstanceCount(It.IsAny<int>())).Callback<int>(announced.Add).Returns(Task.CompletedTask);

        (await _sut.MonitorTickAsync()).Should().ContainSingle();
        live.Exit(instance.ProcessId);
        var tracked = await _sut.MonitorTickAsync();

        tracked.Should().BeEmpty();
        announced.Should().Equal(1, 0);
    }

    private static DomainGameServer Running(string id, int processId)
    {
        var server = new DomainGameServer
        {
            Id = id,
            Name = id,
            HeadlessClients = [],
            Status = new GameServerStatus { Running = true }
        };
        TestProcess.Assign(server, new TrackedProcess(processId, HeadlessClientStart, "test-boot", 50));
        return server;
    }
}
