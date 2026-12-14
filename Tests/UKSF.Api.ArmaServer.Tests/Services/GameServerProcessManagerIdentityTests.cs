using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServerProcessManagerIdentityTests : GameServerProcessManagerTestBase
{
    private readonly Process _process = Process.GetCurrentProcess();

    [Fact]
    public void KillOwned_WithTheRecordedIdentity_SignalsThatProcessOnly()
    {
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);

        _mockProcessUtilities.Object.KillOwned(TestProcess.Current()).Should().BeSameAs(_process);

        _mockProcessUtilities.Verify(x => x.KillProcess(_process), Times.Once);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
    }

    [Fact]
    public void Probe_WhenThePidWasReusedByAnotherProcess_IsGone()
    {
        OwnedProcesses.Probe(TestProcess.Reused(TestProcess.Current())).Should().Be(OwnedProcessState.Gone);
    }

    [Fact]
    public void KillOwned_WhenThePidWasReusedByAnotherProcess_KillsNothing()
    {
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);

        _mockProcessUtilities.Object.KillOwned(TestProcess.Reused(TestProcess.Current())).Should().BeNull();

        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task Monitor_WhenTheServerPidWasReused_ResetsTheServerWithoutKillingTheStranger()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            Status = new GameServerStatus { StopPhase = StopPhase.Delivering, StopPhaseEnteredAt = DateTime.UtcNow.AddMinutes(-10) }
        };
        TestProcess.Assign(server, TestProcess.Reused(TestProcess.Current()));
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);
        var calls = 0;
        _mockContext.Setup(x => x.Get()).Returns(() => ++calls == 1 ? new List<DomainGameServer> { server } : new List<DomainGameServer>());

        _sut.EnsureMonitorRunning();
        await Task.Delay(1000);

        server.ProcessId.Should().BeNull();
        server.ProcessStartTicks.Should().BeNull();
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task Monitor_WhenTheStopWatchdogExpiredAndTheServerIsAlive_WarnsAndKillsNothing()
    {
        var server = new DomainGameServer
        {
            Id = "s1",
            Name = "Test",
            Status = new GameServerStatus
            {
                Running = true,
                StopPhase = StopPhase.Delivering,
                StopRequestedAt = DateTime.UtcNow.AddMinutes(-20),
                StopPhaseEnteredAt = DateTime.UtcNow.AddMinutes(-10),
                KillAllowedAt = DateTime.UtcNow.AddMinutes(-5)
            }
        };
        TestProcess.Assign(server, TestProcess.Current());
        _servers.Add(server);
        _mockProcessUtilities.Setup(x => x.FindProcessById(_process.Id)).Returns(_process);
        var calls = 0;
        _mockContext.Setup(x => x.Get()).Returns(() => ++calls <= 2 ? new List<DomainGameServer> { server } : new List<DomainGameServer>());

        _sut.EnsureMonitorRunning();
        await Task.Delay(1000);

        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
        server.ProcessId.Should().Be(_process.Id);
        server.Status.KillAllowedAt.Should().NotBeNull();
        _mockLogger.Verify(x => x.LogWarning(It.Is<string>(message => message.Contains("has not finished stopping"))), Times.Once);
    }
}
