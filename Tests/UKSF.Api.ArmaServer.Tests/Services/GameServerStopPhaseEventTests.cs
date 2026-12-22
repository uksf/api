using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Bson;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Tests.Common;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerStopPhaseEventTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task AdvanceStopPhaseAsync_ToEnding_SetsEndingArmedAndPushes()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ApiPort = 2303,
            ProcessId = 1234,
            HeadlessClients = [new(5001, HeadlessClientStart)],
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "sess-1" }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Ending, "shutdown_ending");

        server.Status.StopPhase.Should().Be(StopPhase.Ending);
        server.Status.StopPhaseEnteredAt.Should().NotBeNull();
        server.Status.StopRequestedAt.Should().NotBeNull();
        server.ProcessId.Should().Be(1234);
        server.HeadlessClients.Select(x => x.ProcessId).Should().Contain(5001);
        server.Status.CurrentMissionSessionId.Should().Be("sess-1");
        _mockMissionSessionService.Verify(x => x.FinaliseKilledSessionAsync(It.IsAny<string>()), Times.Never);
        _mockContext.Verify(x => x.Update(server.Id, It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Once);
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()), Times.Once);
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_ToEnding_PreservesExistingStopRequestedAt()
    {
        var requested = DateTime.UtcNow.AddSeconds(-3);
        var server = new DomainGameServer
        {
            Id = "s1",
            ApiPort = 2303,
            ProcessId = 1,
            Status = new GameServerStatus { StopPhase = StopPhase.Ending, StopRequestedAt = requested }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Ending, "shutdown_ending");

        server.Status.StopRequestedAt.Should().Be(requested);
        server.Status.StopPhaseEnteredAt.Should().NotBeNull();
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_NeverRegressesPhase()
    {
        var enteredAt = DateTime.UtcNow.AddSeconds(-30);
        var server = new DomainGameServer
        {
            Id = "s1",
            ApiPort = 2303,
            ProcessId = 1,
            Status = new GameServerStatus
            {
                StopPhase = StopPhase.Saving,
                StopPhaseEnteredAt = enteredAt,
                StopRequestedAt = enteredAt
            }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Ending, "shutdown_ending");

        server.Status.StopPhase.Should().Be(StopPhase.Saving);
        server.Status.StopPhaseEnteredAt.Should().Be(enteredAt);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()), Times.Never);
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_ToSaving_SetsSavingArmedWithoutClearingState()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            ApiPort = 2303,
            ProcessId = 1234,
            HeadlessClients = [new(5001, HeadlessClientStart)],
            Status = new GameServerStatus
            {
                StopPhase = StopPhase.Ending,
                StopRequestedAt = DateTime.UtcNow.AddSeconds(-4),
                CurrentMissionSessionId = "sess-1"
            }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Saving, "shutdown_saving");

        server.Status.StopPhase.Should().Be(StopPhase.Saving);
        server.Status.StopPhaseEnteredAt.Should().NotBeNull();
        server.ProcessId.Should().Be(1234);
        server.HeadlessClients.Select(x => x.ProcessId).Should().Contain(5001);
        server.Status.CurrentMissionSessionId.Should().Be("sess-1");
        _mockMissionSessionService.Verify(x => x.FinaliseKilledSessionAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_ToStopping_SetsStoppingArmedWithoutClearingState()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            ApiPort = 2303,
            ProcessId = 1234,
            HeadlessClients = [new(5001, HeadlessClientStart)],
            Status = new GameServerStatus
            {
                StopPhase = StopPhase.Saving,
                StopRequestedAt = DateTime.UtcNow.AddSeconds(-8),
                CurrentMissionSessionId = "sess-1"
            }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Stopping, "shutdown_stopping");

        server.Status.StopPhase.Should().Be(StopPhase.Stopping);
        server.Status.StopPhaseEnteredAt.Should().NotBeNull();
        server.ProcessId.Should().Be(1234);
        server.HeadlessClients.Select(x => x.ProcessId).Should().Contain(5001);
        server.Status.CurrentMissionSessionId.Should().Be("sess-1");
        _mockMissionSessionService.Verify(x => x.FinaliseKilledSessionAsync(It.IsAny<string>()), Times.Never);
        _mockOpSessionCaptureService.Verify(x => x.CaptureEndedAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_ToStopping_WhenNoMatchingServer_LogsWarning()
    {
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns((DomainGameServer)null);

        await _sut.AdvanceStopPhaseAsync(9999, StopPhase.Stopping, "shutdown_stopping");

        _mockLogger.Verify(x => x.LogWarning(It.Is<string>(s => s.Contains("9999"))), Times.Once);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_ToDelivering_AdvancesFromSaving()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            ApiPort = 2303,
            ProcessId = 1,
            Status = new GameServerStatus { StopPhase = StopPhase.Saving, StopPhaseEnteredAt = DateTime.UtcNow }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Delivering, "shutdown_delivering");

        server.Status.StopPhase.Should().Be(StopPhase.Delivering);
        _mockContext.Verify(x => x.Update(server.Id, It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Once);
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_ToDelivering_ArrivingAfterStopping_DoesNotRegress()
    {
        var enteredAt = DateTime.UtcNow.AddSeconds(-2);
        var server = new DomainGameServer
        {
            Id = "s1",
            ApiPort = 2303,
            ProcessId = 1,
            Status = new GameServerStatus { StopPhase = StopPhase.Stopping, StopPhaseEnteredAt = enteredAt }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Delivering, "shutdown_delivering");

        server.Status.StopPhase.Should().Be(StopPhase.Stopping);
        server.Status.StopPhaseEnteredAt.Should().Be(enteredAt);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }

    [Fact]
    public async Task AdvanceStopPhaseAsync_ToStopping_AfterDelivering_Advances()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            ApiPort = 2303,
            ProcessId = 1,
            Status = new GameServerStatus { StopPhase = StopPhase.Delivering, StopPhaseEnteredAt = DateTime.UtcNow }
        };
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Stopping, "shutdown_stopping");

        server.Status.StopPhase.Should().Be(StopPhase.Stopping);
        _mockContext.Verify(x => x.Update(server.Id, It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Once);
    }
}
