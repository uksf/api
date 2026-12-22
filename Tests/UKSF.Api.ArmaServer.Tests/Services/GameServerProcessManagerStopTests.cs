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

public class GameServerProcessManagerStopTests : GameServerProcessManagerTestBase
{
    [Fact]
    public async Task StopServerAsync_SetsProvisionalEndingAndPushes()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ApiPort = 2303,
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "sess-1" }
        };
        _servers.Add(server);
        BsonDocument written = null;
        _mockContext.Setup(x => x.Update(server.Id, It.IsAny<UpdateDefinition<DomainGameServer>>()))
                    .Callback<string, UpdateDefinition<DomainGameServer>>((_, update) => written = update.RenderUpdate().AsBsonDocument)
                    .Returns(Task.CompletedTask);

        await _sut.StopServerAsync(server);

        server.Status.StopPhase.Should().Be(StopPhase.Ending);
        server.Status.StopRequestedAt.Should().NotBeNull();
        server.Status.StopPhaseEnteredAt.Should().BeNull();
        var set = written["$set"].AsBsonDocument;
        set.Names.Should().BeEquivalentTo("status.stopPhase", "status.stopRequestedAt", "status.stopPhaseEnteredAt", "status.killAllowedAt");
        set["status.stopPhase"].AsInt32.Should().Be((int)StopPhase.Ending);
        set["status.stopRequestedAt"].ToUniversalTime().Should().BeCloseTo(server.Status.StopRequestedAt!.Value, TimeSpan.FromMilliseconds(1));
        set["status.stopPhaseEnteredAt"].IsBsonNull.Should().BeTrue();
        set["status.killAllowedAt"].ToUniversalTime().Should().BeCloseTo(server.Status.KillAllowedAt!.Value, TimeSpan.FromMilliseconds(1));
        _mockServersClient.Verify(x => x.ReceiveServerUpdate(It.IsAny<GameServerUpdate>()), Times.Once);
    }

    [Fact]
    public async Task StopServerAsync_SetsShortTimeoutOnShutdownRequest_ToAvoidBlockingTheServerLock()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ApiPort = 2303,
            ProcessId = 1234,
            ProcessStartedAt = TestProcess.StartedAt(Process.GetCurrentProcess())!.Value,
            Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "sess-1" }
        };
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(1234)).Returns(Process.GetCurrentProcess());
        var httpClient = new HttpClient(new MockHttpMessageHandler(HttpStatusCode.OK));
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(httpClient);
        TestProcess.Sight(server.ServerProcess);

        await _sut.StopServerAsync(server);

        httpClient.Timeout.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task StopServerAsync_WhenLaunchingWithoutIdentityAndWithEmptyMission_ClearsTheRow()
    {
        var hostReads = HostSightings.SpyReportingEveryPidLive();
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 1234,
            HeadlessClients = [],
            Status = new GameServerStatus
            {
                Running = false,
                Launching = true,
                Mission = ""
            }
        };
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(1234)).Returns((Process)null);

        await _sut.StopServerAsync(server);

        server.ProcessId.Should().BeNull();
        server.Status.Running.Should().BeFalse();
        server.Status.Launching.Should().BeFalse();
        hostReads.Should().BeEmpty();
    }
}
