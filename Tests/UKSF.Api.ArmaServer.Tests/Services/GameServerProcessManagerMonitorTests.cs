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
    public async Task Monitor_WhenNoServersAndNoOrphanedProcesses_ExitsAndPushesZeroCount()
    {
        var reads = 0;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _mockContext.Setup(x => x.Get())
                    .Returns(() =>
                        {
                            if (++reads == 3)
                            {
                                finished.TrySetResult();
                            }

                            return new List<DomainGameServer>();
                        }
                    );
        _mockServersClient.Setup(x => x.ReceiveInstanceCount(0)).Returns(Task.CompletedTask);

        _sut.EnsureMonitorRunning();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

        reads.Should().Be(3);
        _mockServersClient.Verify(x => x.ReceiveInstanceCount(0), Times.Once);
    }
}
