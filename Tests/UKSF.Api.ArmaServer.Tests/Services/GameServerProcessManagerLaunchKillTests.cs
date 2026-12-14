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
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public class GameServerProcessManagerLaunchKillTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task KillServerAsync_ClearsStateAndPersistsAndPushes()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            LaunchedBy = "user1",
            HeadlessClients = [],
            Status = new GameServerStatus { Running = true }
        };
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(1234)).Returns((Process)null);

        await _sut.KillServerAsync(server);

        server.ProcessId.Should().BeNull();
        server.LaunchedBy.Should().BeNull();
        server.Status.Running.Should().BeFalse();
        _mockContext.Verify(x => x.Update(server.Id, It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Once);
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.Is<GameServerUpdate>(u => u.Server.Id == "s1")), Times.Once);
    }

    [Fact]
    public async Task KillServerAsync_KillsHeadlessClients()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            ProcessStartedAt = HeadlessClientStart,
            HeadlessClients = [new(5001, HeadlessClientStart), new(5002, HeadlessClientStart)],
            Status = new GameServerStatus { Running = true }
        };
        _servers.Add(server);
        var live = TestProcess.Sight([.. server.HeadlessClients]);
        _mockProcessUtilities.Setup(x => x.FindProcessById(It.IsAny<int>())).Callback<int>(live.Exit).Returns((Process)null);

        await _sut.KillServerAsync(server);

        _mockProcessUtilities.Verify(x => x.FindProcessById(5001), Times.Once);
        _mockProcessUtilities.Verify(x => x.FindProcessById(5002), Times.Once);
        server.HeadlessClients.Should().BeEmpty();
    }

    [Fact]
    public async Task KillServerAsync_FinalisesActiveSession()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = null,
            HeadlessClients = [],
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "session-1" }
        };
        _servers.Add(server);

        await _sut.KillServerAsync(server);

        _mockMissionStatsService.Verify(x => x.FinaliseKilledSessionAsync("session-1"), Times.Once);
        _mockOpSessionCaptureService.Verify(x => x.CaptureEndedAsync("session-1"), Times.Once);
    }

    [Fact]
    public async Task KillAllAsync_ClearsAllServersAndReturnsKillCount()
    {
        var startedAt = DateTime.UtcNow;
        var servers = new List<DomainGameServer>
        {
            new()
            {
                Id = "s1",
                ProcessId = 1234,
                ProcessStartedAt = startedAt,
                HeadlessClients = [],
                Status = new GameServerStatus { Running = true }
            },
            new()
            {
                Id = "s2",
                ProcessId = 5678,
                ProcessStartedAt = startedAt,
                HeadlessClients = [],
                Status = new GameServerStatus { Running = true }
            }
        };
        _mockContext.Setup(x => x.Get()).Returns(servers);
        _mockProcessUtilities.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns((Process)null);

        var killed = await _sut.KillAllAsync(_sut.KillAllTargets());

        killed.Should().Be(0);
        servers.Should()
               .AllSatisfy(s =>
                   {
                       s.ProcessId.Should().BeNull();
                       s.Status.Running.Should().BeFalse();
                   }
               );
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Exactly(2));
    }

    [Fact]
    public async Task KillAllAsync_WhenOneProcessThrowsOnKill_StillKillsOthersAndClearsOnlyTheExitedServer()
    {
        var startedAt = TestProcess.StartedAt(Process.GetCurrentProcess())!.Value;
        var servers = new List<DomainGameServer>
        {
            new()
            {
                Id = "s1",
                ProcessId = 1234,
                ProcessStartedAt = startedAt,
                HeadlessClients = [],
                Status = new GameServerStatus { Running = true }
            },
            new()
            {
                Id = "s2",
                ProcessId = 5678,
                ProcessStartedAt = startedAt,
                HeadlessClients = [],
                Status = new GameServerStatus { Running = true }
            }
        };
        _mockContext.Setup(x => x.Get()).Returns(servers);
        var process1 = Process.GetCurrentProcess();
        var process2 = Process.GetCurrentProcess();
        _mockProcessUtilities.Setup(x => x.FindProcessById(1234)).Returns(process1);
        _mockProcessUtilities.Setup(x => x.FindProcessById(5678)).Returns(process2);
        _mockProcessUtilities.Setup(x => x.KillProcess(process1, It.IsAny<bool>())).Throws<Win32Exception>();
        var live = TestProcess.Sight(new TrackedProcess(1234, startedAt), new TrackedProcess(5678, startedAt));
        _mockProcessUtilities.Setup(x => x.KillProcess(process2, It.IsAny<bool>())).Callback(() => live.Exit(5678));

        var killed = await _sut.KillAllAsync(_sut.KillAllTargets());

        killed.Should().Be(2);
        _mockProcessUtilities.Verify(x => x.KillProcess(process2, It.IsAny<bool>()), Times.Once);
        servers[0].ProcessId.Should().Be(1234);
        servers[0].Status.Running.Should().BeTrue();
        servers[1].ProcessId.Should().BeNull();
        servers[1].Status.Running.Should().BeFalse();
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Once);
    }
}
