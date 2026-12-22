using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class GameServerKillSelectionTests : GameServerProcessManagerTestBase, IDisposable
{
    private static readonly TrackedProcess Confirmed = new(6001, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 100);
    private static readonly TrackedProcess AlreadyGone = new(6002, new DateTime(2026, 12, 1, 7, 0, 1, DateTimeKind.Utc), "boot-a", 101);
    private static readonly TrackedProcess UnreadableHeadless = new(6003, new DateTime(2026, 12, 1, 7, 0, 2, DateTimeKind.Utc), "boot-a", 102);
    private readonly Dictionary<int, ProcessSighting> _sightings = [];

    private readonly Process _sleeper =
        Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo("ping", "-n 30 127.0.0.1") : new ProcessStartInfo("sleep", "30"))!;

    private readonly DomainGameServer _killed = new()
    {
        Id = "a",
        Name = "Alpha",
        Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "session-a" }
    };

    private readonly DomainGameServer _gone = new()
    {
        Id = "b",
        Name = "Bravo",
        Status = new GameServerStatus { Running = true, CurrentMissionSessionId = "session-b" }
    };

    private readonly DomainGameServer _headlessOnly = new()
    {
        Id = "c",
        Name = "Charlie",
        HeadlessClients = [UnreadableHeadless]
    };

    public GameServerKillSelectionTests()
    {
        OwnedProcesses.SightingReader.Value = processId =>
        {
            lock (_sightings)
            {
                return _sightings.GetValueOrDefault(processId, new ProcessSighting(ProcessSight.Absent));
            }
        };
        Sight(Confirmed.ProcessId, new ProcessSighting(ProcessSight.Present, Confirmed.StartedAt, Confirmed.BootId, Confirmed.StartTicks));
        Sight(UnreadableHeadless.ProcessId, new ProcessSighting(ProcessSight.Unreadable));
        TestProcess.Assign(_killed, Confirmed);
        TestProcess.Assign(_gone, AlreadyGone);
        _servers.AddRange([_killed, _gone, _headlessOnly]);
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);
        _mockProcessUtilities.Setup(x => x.FindProcessById(Confirmed.ProcessId)).Returns(_sleeper);
        _mockProcessUtilities.Setup(x => x.KillProcess(_sleeper))
                             .Callback(() =>
                                 {
                                     _sleeper.Kill();
                                     Sight(Confirmed.ProcessId, new ProcessSighting(ProcessSight.Absent));
                                 }
                             );
    }

    private void Sight(int processId, ProcessSighting sighting)
    {
        lock (_sightings)
        {
            _sightings[processId] = sighting;
        }
    }

    [Fact]
    public async Task KillAll_ClearsTheConfirmedExitAndLeavesUnselectedRowsAndTheirMissionsToTheMonitor()
    {
        var confirmed = _sut.KillAllTargets();

        var signalled = await _sut.KillAllAsync(confirmed);

        confirmed.Should().Equal(Confirmed);
        signalled.Should().Be(1);
        _killed.ProcessId.Should().BeNull();
        _mockMissionSessionService.Verify(x => x.FinaliseKilledSessionAsync("session-a"), Times.Once);
        _gone.ProcessId.Should().Be(AlreadyGone.ProcessId);
        _gone.Status.CurrentMissionSessionId.Should().Be("session-b");
        _mockMissionSessionService.Verify(x => x.FinaliseKilledSessionAsync("session-b"), Times.Never);
        _headlessOnly.HeadlessClients.Should().Equal(UnreadableHeadless);
        _mockContext.Verify(x => x.Update("b", It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
        _mockContext.Verify(x => x.Update("c", It.IsAny<UpdateDefinition<DomainGameServer>>()), Times.Never);
    }

    public void Dispose()
    {
        StopIfLive(_sleeper);
        _sleeper.Dispose();
    }

    private static void StopIfLive(Process sleeper)
    {
        try
        {
            if (!sleeper.HasExited) sleeper.Kill();
        }
        catch (InvalidOperationException) { }
    }
}
