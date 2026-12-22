using System;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public class GameServersStopAllEligibilityTests : GameServersStopAllTestBase
{
    private readonly DomainGameServer _stored = MainServer();

    public GameServersStopAllEligibilityTests()
    {
        _servers.Add(_stored);
    }

    [Fact]
    public async Task ALoadedServerGetsTheOperatorShutdownAndIsNotKilled()
    {
        TestProcess.Sight(MainProcess);

        await MainIsStoppedWithOneShutdown();

        _stored.Status.StopPhase.Should().Be(StopPhase.Ending);
        _stored.ProcessId.Should().Be(4101);
        _mockProcessUtilities.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task AMissionThatEndedAfterTheSnapshotIsRefused()
    {
        TestProcess.Sight(MainProcess);
        _stored.Status.CurrentMissionSessionId = null;

        await MainIsRefused("No mission is loaded on this server.");

        _stored.Status.StopPhase.Should().Be(StopPhase.None);
    }

    [Fact]
    public async Task AMissionThatLoadedAfterTheSnapshotIsStopped()
    {
        TestProcess.Sight(MainProcess);
        var snapshot = MainServer();
        snapshot.Status.CurrentMissionSessionId = null;

        await IsStoppedFrom(snapshot);
    }

    [Fact]
    public async Task ALaunchThatFinishedAfterTheSnapshotIsStopped()
    {
        TestProcess.Sight(MainProcess);
        var snapshot = MainServer();
        snapshot.Status = new GameServerStatus { Launching = true };

        await IsStoppedFrom(snapshot);
    }

    [Fact]
    public async Task AHeadlessClientPrunedAfterTheSnapshotDoesNotRefuseTheServer()
    {
        TestProcess.Sight(MainProcess);
        var snapshot = MainServer();
        snapshot.HeadlessClients = [new TrackedProcess(5001, HeadlessClientStart)];

        await IsStoppedFrom(snapshot);
    }

    [Fact]
    public async Task AProcessIdThatChangedAfterTheSnapshotDoesNotRefuseTheServer()
    {
        TestProcess.Sight(MainProcess);
        var snapshot = MainServer();
        snapshot.ProcessId = 4001;

        await IsStoppedFrom(snapshot);
    }

    [Fact]
    public async Task ATrackedProcessThatChangedAfterTheSnapshotDoesNotRefuseTheServer()
    {
        TestProcess.Sight(MainProcess);
        var snapshot = MainServer();
        snapshot.ProcessStartedAt = HeadlessClientStart.AddMinutes(-10);

        await IsStoppedFrom(snapshot);
    }

    [Fact]
    public async Task AServerThatExitedAfterTheSnapshotIsLeftOutOfBothLists()
    {
        _stored.Status = new GameServerStatus();

        var result = await StopAll(MainServer());

        result.Stopped.Should().BeEmpty();
        result.NotStopped.Should().BeEmpty();
        _posts.Should().BeEmpty();
    }

    [Fact]
    public async Task ALaunchingServerIsRefused()
    {
        _stored.Status = new GameServerStatus { Launching = true };

        await MainIsRefused("The server is still launching.");
    }

    [Fact]
    public async Task AServerWithAnUnreadableStatusIsRefused()
    {
        _stored.Status = null;

        await MainIsRefused("The server status could not be read.");
    }

    [Fact]
    public async Task ADeletedServerIsRefused()
    {
        _servers.Clear();

        await MainIsRefused("The server no longer exists.");
    }

    [Fact]
    public async Task AStopAcknowledgedAfterTheSnapshotIsNotSentAgain()
    {
        TestProcess.Sight(MainProcess);
        _stored.Status.StopPhase = StopPhase.Saving;
        _stored.Status.StopPhaseEnteredAt = DateTime.UtcNow;

        await MainIsRefused("The server is already stopping.");
    }

    [Fact]
    public async Task AnUnacknowledgedStopIsSentAgain()
    {
        TestProcess.Sight(MainProcess);
        _stored.Status.StopPhase = StopPhase.Ending;

        await MainIsStoppedWithOneShutdown();
    }

    private async Task IsStoppedFrom(DomainGameServer snapshot)
    {
        var result = await StopAll(snapshot);

        result.Stopped.Should().Equal(new GameServerStopAllStopped("s1", "Main"));
        result.NotStopped.Should().BeEmpty();
        _posts.Should().Equal(MainShutdown);
    }
}
