using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Exceptions;
using Xunit;
using UKSF.Api.ArmaServer.Tests;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerKillGuardTests : GameServerProcessManagerTestBase
{
    private void LiveUntilSignalled(DomainGameServer server)
    {
        server.ProcessStartedAt = HeadlessClientStart;
        var live = TestProcess.Sight(server.ServerProcess);
        var exited = TestProcess.Exited();
        _mockProcessUtilities.Setup(x => x.FindProcessById(server.ProcessId!.Value)).Returns(exited);
        _mockProcessUtilities.Setup(x => x.KillProcess(exited)).Callback(() => live.Exit(server.ProcessId!.Value));
    }

    private static DomainGameServer Server(StopPhase phase, bool running = true, string missionSessionId = "sess-1") =>
        new()
        {
            Id = "s1",
            Name = "Test",
            ProcessId = 999999,
            Status = new GameServerStatus
            {
                StopPhase = phase,
                Running = running,
                CurrentMissionSessionId = missionSessionId
            }
        };

    [Fact]
    public async Task KillServer_WhenThePhaseMovedToSavingAfterTheControllerCheck_RefusesWithoutConfirmation()
    {
        var stale = Server(StopPhase.None);
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(Server(StopPhase.Saving));

        var act = () => _sut.KillServerAsync(stale);

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*persistence data*");
        _mockProcessUtilities.Verify(x => x.FindProcessById(It.IsAny<int>()), Times.Never);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }

    [Fact]
    public async Task KillServer_WhileSavingWithConfirmation_ResetsTheServer()
    {
        var hostReads = HostSightings.SpyReportingEveryPidLive();
        var current = Server(StopPhase.Saving);
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(current);

        await _sut.KillServerAsync(Server(StopPhase.None), confirmDataLoss: true);

        current.ProcessId.Should().BeNull();
        current.Status.StopPhase.Should().Be(StopPhase.None);
        _mockContext.Verify(x => x.Update(current.Id, It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Once);
        hostReads.Should().BeEmpty();
    }

    [Fact]
    public async Task KillServer_WhenThePidWasReused_DoesNotKillTheStranger()
    {
        var process = Process.GetCurrentProcess();
        var stranger = new TrackedProcess(process.Id, HeadlessClientStart, "boot-a", 500);
        var server = Server(StopPhase.None);
        TestProcess.Assign(server, TestProcess.Reused(stranger));
        TestProcess.Sight(stranger);
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(process.Id)).Returns(process);

        await _sut.KillServerAsync(server);

        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        server.ProcessId.Should().BeNull();
    }

    [Fact]
    public async Task KillServer_AfterVerifyingTheProcess_ChecksOwnershipOfThatProcessOnce()
    {
        var process = Process.GetCurrentProcess();
        var server = Server(StopPhase.None);
        server.ProcessId = process.Id;
        server.ProcessStartedAt = OwnedProcesses.CanonicalStartTime(process.StartTime);
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(process.Id)).Returns(process);
        var live = TestProcess.Sight(server.ServerProcess);
        _mockProcessUtilities.Setup(x => x.KillProcess(process)).Callback(() => live.Exit(process.Id));

        await _sut.KillServerAsync(server);

        _mockProcessUtilities.Verify(x => x.KillProcess(process), Times.Once);
        server.ProcessId.Should().BeNull();
    }

    [Fact]
    public async Task KillServer_OfARowWithNoRecordedIdentityWhosePidIsPresent_KeepsItWithoutSignallingAndWarns()
    {
        var server = Server(StopPhase.None);
        TestProcess.Sight(new TrackedProcess(999999, HeadlessClientStart));
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(server);

        await _sut.KillServerAsync(server);

        server.ProcessId.Should().Be(999999);
        _mockProcessUtilities.Verify(x => x.FindProcessById(It.IsAny<int>()), Times.Never);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        _mockLogger.Verify(x => x.LogWarning("'Test' (PID 999999) is not proven to have exited, so its process state is kept"), Times.Once);
    }

    [Fact]
    public async Task KillServer_OfARowWhoseRecordedIdentityIsUnreadable_KeepsIt()
    {
        var server = Server(StopPhase.None);
        server.ProcessStartedAt = HeadlessClientStart;
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(server);
        OwnedProcesses.SightingReader.Value = _ => new ProcessSighting(ProcessSight.Unreadable);

        await _sut.KillServerAsync(server);

        server.ProcessId.Should().Be(999999);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task KillAll_WhenAServerWasAddedWhileWaitingForLocks_RefusesAndKillsNothing()
    {
        _mockContext.SetupSequence(x => x.Get())
                    .Returns(new List<DomainGameServer> { Server(StopPhase.None) })
                    .Returns(
                        new List<DomainGameServer>
                        {
                            Server(StopPhase.None),
                            new()
                            {
                                Id = "s2",
                                Name = "New",
                                Status = new GameServerStatus { StopPhase = StopPhase.Saving }
                            }
                        }
                    );

        var act = () => _sut.KillAllAsync([], confirmDataLoss: false);

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*server list changed*");
    }

    [Fact]
    public async Task KillAll_WhenAServerIsSavingUnderTheLock_RefusesWithoutConfirmationAndKillsNothing()
    {
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer> { Server(StopPhase.Delivering) });

        var act = () => _sut.KillAllAsync(_sut.KillAllTargets());

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("Test still saving*");
    }

    [Fact]
    public async Task KillAll_WhenAServerIsSavingWithConfirmation_KillsAndResets()
    {
        var server = Server(StopPhase.Saving);
        LiveUntilSignalled(server);
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer> { server });
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(server);

        await _sut.KillAllAsync(_sut.KillAllTargets(), confirmDataLoss: true);

        server.ProcessId.Should().BeNull();
        server.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task KillServer_WhenNoMissionHasStarted_KillsWithoutConfirmation()
    {
        var current = Server(StopPhase.Ending, missionSessionId: null);
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(current);

        await _sut.KillServerAsync(current);

        current.ProcessId.Should().BeNull();
        current.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task KillAll_WhenNoMissionHasStarted_KillsWithoutConfirmation()
    {
        var server = Server(StopPhase.Ending, missionSessionId: null);
        LiveUntilSignalled(server);
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer> { server });
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(server);

        await _sut.KillAllAsync(_sut.KillAllTargets());

        server.ProcessId.Should().BeNull();
        server.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task KillServer_WhileDeliveringWithNoRecordedMissionSession_RefusesWithoutConfirmation()
    {
        var current = Server(StopPhase.Delivering, missionSessionId: null);
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(current);

        var act = () => _sut.KillServerAsync(current);

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("*persistence data*");
        current.ProcessId.Should().Be(999999);
    }

    [Fact]
    public async Task KillAll_WhileSavingWithNoRecordedMissionSession_RefusesWithoutConfirmation()
    {
        var server = Server(StopPhase.Saving, missionSessionId: null);
        _mockContext.Setup(x => x.Get()).Returns(new List<DomainGameServer> { server });

        var act = () => _sut.KillAllAsync(_sut.KillAllTargets());

        await act.Should().ThrowAsync<BadRequestException>().WithMessage("Test still saving*");
        server.ProcessId.Should().Be(999999);
    }

    [Fact]
    public async Task Stop_WhenTheServerIsAlreadySavingAndNotRunning_DoesNotKillIt()
    {
        var server = Server(StopPhase.Saving, running: false);
        _servers.Add(server);

        await _sut.StopServerAsync(server);

        server.ProcessId.Should().Be(999999);
        server.Status.StopPhase.Should().Be(StopPhase.Saving);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
        _mockLogger.Verify(x => x.LogWarning(It.Is<string>(m => m.Contains("already stopping"))), Times.Once);
    }

    [Fact]
    public async Task Stop_WhenTheStoredServerMovedToSavingAfterTheControllerRead_DoesNotKillIt()
    {
        var current = Server(StopPhase.Saving, running: false);
        _mockContext.Setup(x => x.GetSingle("s1")).Returns(current);

        await _sut.StopServerAsync(Server(StopPhase.None, running: false));

        current.ProcessId.Should().Be(999999);
        _mockContext.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
        _mockLogger.Verify(x => x.LogWarning(It.Is<string>(m => m.Contains("already stopping"))), Times.Once);
    }
}
