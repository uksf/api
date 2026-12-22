using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Core.Processes;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerGenerationTests : GameServerProcessManagerTestBase
{
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly DateTime _processStart;

    public GameServerProcessManagerGenerationTests()
    {
        _processStart = TestProcess.StartedAt(_process)!.Value;
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);
    }

    private DomainGameServer Server(GameServerStatus status = null) =>
        new()
        {
            Id = "s1",
            Name = "Test",
            Port = 2302,
            ApiPort = 2303,
            ProcessId = _process.Id,
            ProcessStartedAt = _processStart,
            Status = status ?? new GameServerStatus { Running = true }
        };

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SingleServerCommand_RejectsAReplacementProcess(bool kill, bool headless)
    {
        var requested = Server();
        var current = Server();
        if (headless)
        {
            current.HeadlessClients = [new TrackedProcess(123, _processStart)];
        }
        else
        {
            requested.ProcessStartedAt = _processStart.AddMinutes(-1);
        }

        _servers.Add(current);
        var command = () => kill ? _sut.KillServerAsync(requested, true) : _sut.StopServerAsync(requested);

        await command.Should().ThrowAsync<BadRequestException>().WithMessage("*process*changed*");
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        _mockHttpClientFactory.Verify(x => x.CreateClient(It.IsAny<string>()), Times.Never);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }

    [Fact]
    public async Task Monitor_WhenTheRecordMovedToANewProcessAfterTheSnapshot_LeavesTheNewProcessAlone()
    {
        var stale = Server();
        stale.ProcessId = 1;
        var current = Server();
        _servers.Add(current);
        var probed = new List<int>();
        OwnedProcesses.SightingReader.Value = processId =>
        {
            probed.Add(processId);
            return processId == current.ProcessId
                ? new ProcessSighting(ProcessSight.Present, current.ProcessStartedAt, current.ProcessBootId, current.ProcessStartTicks)
                : new ProcessSighting(ProcessSight.Absent);
        };

        await _sut.CheckServer(stale);

        current.ProcessId.Should().Be(_process.Id);
        probed.Should().Contain(_process.Id);
        probed.Should().NotContain(1);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }

    [Fact]
    public async Task KillServer_WhenAStoredHeadlessClientPidWasReused_DoesNotKillTheStranger()
    {
        var server = Server(new GameServerStatus());
        server.ProcessId = null;
        server.ProcessStartedAt = null;
        server.HeadlessClients = [TestProcess.Reused(TestProcess.Current())];
        _servers.Add(server);

        await _sut.KillServerAsync(server);

        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        server.HeadlessClients.Should().BeEmpty();
    }

    [Fact]
    public async Task KillAll_WhenTheForeignPidIsLiveWithAnotherStartIdentity_SignalsOnlyTheOwnedProcess()
    {
        await KillAllLeavesTheForeignServer(new ProcessSighting(ProcessSight.Present, _processStart.AddMinutes(3), "boot-now", 999));
    }

    [Fact]
    public async Task KillAll_WhenTheForeignPidIsMissing_SignalsOnlyTheOwnedProcess()
    {
        await KillAllLeavesTheForeignServer(new ProcessSighting(ProcessSight.Absent));
    }

    private async Task KillAllLeavesTheForeignServer(ProcessSighting foreignSighting)
    {
        var owned = Server();
        var foreign = Server();
        foreign.Id = "foreign";
        foreign.Name = "Other";
        foreign.ProcessId = _process.Id + 1000;
        foreign.ProcessStartedAt = _processStart.AddMinutes(-5);
        foreign.ProcessBootId = "other-boot";
        foreign.ProcessStartTicks = 100;
        _servers.Add(owned);
        _servers.Add(foreign);
        var ownedId = owned.ProcessId!.Value;
        var foreignId = foreign.ProcessId!.Value;
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);
        var exited = TestProcess.Exited();
        var foreignProcess = TestProcess.Exited();
        var probed = new List<int>();
        var killed = false;
        OwnedProcesses.SightingReader.Value = processId =>
        {
            probed.Add(processId);
            if (processId == foreignId)
            {
                return foreignSighting;
            }

            return !killed && processId == ownedId
                ? new ProcessSighting(ProcessSight.Present, owned.ProcessStartedAt, owned.ProcessBootId, owned.ProcessStartTicks)
                : new ProcessSighting(ProcessSight.Absent);
        };
        _mockProcessUtilities.Setup(x => x.FindProcessById(ownedId)).Returns(exited);
        _mockProcessUtilities.Setup(x => x.FindProcessById(foreignId)).Returns(foreignProcess);
        _mockProcessUtilities.Setup(x => x.KillProcess(exited)).Callback(() => killed = true);

        var signalled = await _sut.KillAllAsync(_sut.KillAllTargets());

        signalled.Should().Be(1);
        probed.Should().Contain(ownedId);
        probed.Should().Contain(foreignId);
        _mockProcessUtilities.Verify(x => x.KillProcess(exited), Times.Once);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
        _mockProcessUtilities.Verify(x => x.FindProcessById(foreignId), Times.Never);
        owned.ProcessId.Should().BeNull();
        foreign.ProcessId.Should().Be(foreignId);
        exited.Dispose();
        foreignProcess.Dispose();
    }

    [Fact]
    public async Task RecordMissionSession_WhenAnOlderSessionEnds_KeepsTheCurrentSession()
    {
        var server = Server(new GameServerStatus { Running = true, CurrentMissionSessionId = "B" });
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.RecordMissionSessionAsync(2303, "A", started: false, null, () => Task.CompletedTask);

        server.Status.CurrentMissionSessionId.Should().Be("B");
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }

    [Fact]
    public async Task RecordMissionSession_WhenTheCurrentSessionEnds_ClearsIt()
    {
        var server = Server(new GameServerStatus { Running = true, CurrentMissionSessionId = "B" });
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.RecordMissionSessionAsync(2303, "B", started: false, null, () => Task.CompletedTask);

        server.Status.CurrentMissionSessionId.Should().BeNull();
    }

    [Fact]
    public async Task HandleServerStatus_DoesNotRestoreACachedSessionOverTheRecordedOne()
    {
        var server = Server(new GameServerStatus { Running = true, CurrentMissionSessionId = "A" });
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);
        await _sut.HandleServerStatusAsync(2303, new Dictionary<string, object>());

        server.Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "B" };
        await _sut.HandleServerStatusAsync(2303, new Dictionary<string, object>());

        server.Status.CurrentMissionSessionId.Should().Be("B");
    }

    [Fact]
    public async Task StopPhaseEvent_SentBeforeTheCurrentProcessStarted_IsIgnored()
    {
        var server = Server();
        _servers.Add(server);
        _mockContext.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameServer, bool>>())).Returns(server);

        await _sut.AdvanceStopPhaseAsync(2303, StopPhase.Saving, "shutdown_saving", _processStart.AddMinutes(-1));

        server.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task Monitor_WhenShutdownIntentIsUnknown_DoesNotRetry()
    {
        var server = Server(
            new GameServerStatus
            {
                Running = true,
                StopPhase = StopPhase.Ending,
                StopRequestedAt = DateTime.UtcNow
            }
        );
        _servers.Add(server);
        var handler = new MockHttpMessageHandler(HttpStatusCode.OK);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler));

        await _sut.CheckServer(server);

        handler.RequestCount.Should().Be(0);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task StopServer_WhenShutdownIsUnacknowledged_ResendsWithoutResettingTheStopTimer()
    {
        var requestedAt = DateTime.UtcNow.AddMinutes(-1);
        var server = Server(
            new GameServerStatus
            {
                Running = true,
                CurrentMissionSessionId = "sess-1",
                StopPhase = StopPhase.Ending,
                StopRequestedAt = requestedAt
            }
        );
        _servers.Add(server);
        var handler = new MockHttpMessageHandler(HttpStatusCode.OK);
        _mockHttpClientFactory.Setup(x => x.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler));

        await _sut.StopServerAsync(server);

        handler.RequestCount.Should().Be(1);
        server.Status.StopRequestedAt.Should().Be(requestedAt);
    }
}
