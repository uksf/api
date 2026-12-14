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
        var callCount = 0;
        _mockContext.Setup(x => x.Get())
                    .Returns(() =>
                        {
                            callCount++;
                            return callCount == 1 ? new List<DomainGameServer> { server } : new List<DomainGameServer>();
                        }
                    );

        _sut.EnsureMonitorRunning();
        await Task.Delay(1000);

        server.ProcessId.Should().BeNull();
        server.Status.Running.Should().BeFalse();
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.Is<GameServerUpdate>(u => u.Server.Id == "s1")), Times.Once);
    }

    [Fact]
    public async Task Monitor_WhenNoServersAndNoOrphanedProcesses_ExitsAndPushesZeroCount()
    {
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer>());

        _sut.EnsureMonitorRunning();
        await Task.Delay(500);

        _mockServersClient.Verify(x => x.ReceiveInstanceCount(0), Times.Once);
    }
}
