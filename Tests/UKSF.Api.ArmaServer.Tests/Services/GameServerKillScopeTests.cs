using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Exceptions;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class GameServerKillScopeTests : GameServerProcessManagerTestBase, IDisposable
{
    private static readonly TrackedProcess Dedicated = new(5001, new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), "boot-a", 100);
    private static readonly TrackedProcess Headless = new(5002, new DateTime(2026, 12, 1, 7, 0, 1, DateTimeKind.Utc), "boot-a", 101);
    private readonly Dictionary<int, ProcessSighting> _sightings = [];
    private readonly List<int> _signalled = [];
    private readonly List<Process> _sleepers = [];
    private readonly List<int> _sleeperIds = [];

    private readonly DomainGameServer _server = new()
    {
        Id = "s1",
        Name = "Alpha",
        Status = new GameServerStatus { Running = true }
    };

    public GameServerKillScopeTests()
    {
        OwnedProcesses.SightingReader.Value = processId =>
        {
            lock (_sightings)
            {
                return _sightings.GetValueOrDefault(processId, new ProcessSighting(ProcessSight.Absent));
            }
        };
        _servers.Add(_server);
        _mockContext.Setup(x => x.Get()).Returns(() => _servers);
    }

    private void Live(TrackedProcess tracked, bool exitsWhenSignalled = true)
    {
        Sight(tracked.ProcessId, Present(tracked));
        var sleeper = Process.Start(OperatingSystem.IsWindows() ? new ProcessStartInfo("ping", "-n 30 127.0.0.1") : new ProcessStartInfo("sleep", "30"))!;
        _sleepers.Add(sleeper);
        _sleeperIds.Add(sleeper.Id);
        _mockProcessUtilities.Setup(x => x.FindProcessById(tracked.ProcessId)).Returns(sleeper);
        _mockProcessUtilities.Setup(x => x.KillProcess(sleeper))
                             .Callback(() =>
                                 {
                                     _signalled.Add(tracked.ProcessId);
                                     if (!exitsWhenSignalled) return;
                                     sleeper.Kill();
                                     Sight(tracked.ProcessId, new ProcessSighting(ProcessSight.Absent));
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

    private static ProcessSighting Present(TrackedProcess tracked) => new(ProcessSight.Present, tracked.StartedAt, tracked.BootId, tracked.StartTicks);

    [Fact]
    public async Task Kill_OfAMatchingServer_SignalsItThenItsMatchingHeadlessClientAndClearsBoth()
    {
        Live(Dedicated);
        Live(Headless);
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [Headless];

        await _sut.KillServerAsync(_server);

        _signalled.Should().Equal(Dedicated.ProcessId, Headless.ProcessId);
        _server.ProcessId.Should().BeNull();
        _server.HeadlessClients.Should().BeEmpty();
    }

    [Fact]
    public async Task Kill_WhenThePidIsReusedBetweenOpenAndProbe_SignalsNothing()
    {
        Live(Dedicated);
        TestProcess.Assign(_server, Dedicated);
        _mockProcessUtilities.Setup(x => x.FindProcessById(Dedicated.ProcessId))
                             .Callback(() => Sight(Dedicated.ProcessId, Present(TestProcess.Reused(Dedicated))))
                             .Returns(_sleepers[0]);

        await _sut.KillServerAsync(_server);

        _signalled.Should().BeEmpty();
    }

    [Fact]
    public void KillOwned_WhenThePidIsReusedBetweenOpenAndProbe_SignalsNothing()
    {
        Live(Dedicated);
        _mockProcessUtilities.Setup(x => x.FindProcessById(Dedicated.ProcessId))
                             .Callback(() => Sight(Dedicated.ProcessId, Present(TestProcess.Reused(Dedicated))))
                             .Returns(_sleepers[0]);

        _mockProcessUtilities.Object.KillOwned(Dedicated).Should().BeNull();

        _signalled.Should().BeEmpty();
    }

    [Fact]
    public async Task Kill_OfAnUnreadableServer_KeepsItsRow()
    {
        TestProcess.Assign(_server, Dedicated);
        Sight(Dedicated.ProcessId, new ProcessSighting(ProcessSight.Unreadable));

        await _sut.KillServerAsync(_server);

        _server.ProcessId.Should().Be(Dedicated.ProcessId);
        _server.ProcessStartTicks.Should().Be(Dedicated.StartTicks);
    }

    [Fact]
    public async Task Kill_ThatFails_KeepsTheRowAndItsHeadlessClients()
    {
        Live(Dedicated);
        Live(Headless);
        _mockProcessUtilities.Setup(x => x.KillProcess(_sleepers[0])).Throws(new Win32Exception(5));
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [Headless];

        await _sut.KillServerAsync(_server);

        _server.ProcessId.Should().Be(Dedicated.ProcessId);
        _server.HeadlessClients.Should().Equal(Headless);
        _signalled.Should().BeEmpty();
    }

    [Fact]
    public async Task Kill_ThatTimesOut_KeepsTheRow()
    {
        Live(Dedicated, exitsWhenSignalled: false);
        TestProcess.Assign(_server, Dedicated);

        await _sut.KillServerAsync(_server);

        _signalled.Should().Equal(Dedicated.ProcessId);
        _server.ProcessId.Should().Be(Dedicated.ProcessId);
    }

    [Fact]
    public async Task KillAll_SignalsOnlyTheConfirmedSetAndKeepsAHeadlessClientThatWasUnreadable()
    {
        Live(Dedicated);
        Live(Headless);
        Sight(Headless.ProcessId, new ProcessSighting(ProcessSight.Unreadable));
        _mockProcessUtilities.Setup(x => x.KillProcess(_sleepers[0]))
                             .Callback(() =>
                                 {
                                     _signalled.Add(Dedicated.ProcessId);
                                     _sleepers[0].Kill();
                                     Sight(Dedicated.ProcessId, new ProcessSighting(ProcessSight.Absent));
                                     Sight(Headless.ProcessId, Present(Headless));
                                 }
                             );
        TestProcess.Assign(_server, Dedicated);
        _server.HeadlessClients = [Headless];
        var confirmed = _sut.KillAllTargets();

        await _sut.KillAllAsync(confirmed);

        confirmed.Should().Equal(Dedicated);
        _signalled.Should().Equal(Dedicated.ProcessId);
        _server.ProcessId.Should().BeNull();
        _server.HeadlessClients.Should().Equal(Headless);
    }

    [Fact]
    public async Task Launch_OverAnUnreadableTrackedServer_IsRefused()
    {
        _server.Status = new GameServerStatus();
        TestProcess.Assign(_server, Dedicated);
        Sight(Dedicated.ProcessId, new ProcessSighting(ProcessSight.Unreadable));

        await FluentActions.Invoking(() => _sut.LaunchServerAsync(_server, null, "tester", 1)).Should().ThrowAsync<BadRequestException>();

        _mockProcessUtilities.Verify(
            x => x.LaunchManagedProcess(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ProcessPriorityClass>(),
                It.IsAny<IReadOnlyDictionary<string, string>>()
            ),
            Times.Never
        );
        _server.ProcessId.Should().Be(Dedicated.ProcessId);
    }

    public void Dispose()
    {
        for (var index = 0; index < _sleepers.Count; index++) StopIfLive(_sleepers[index], _sleeperIds[index]);
    }

    private static void StopIfLive(Process sleeper, int processId)
    {
        try
        {
            if (!sleeper.HasExited) sleeper.Kill();
            return;
        }
        catch (InvalidOperationException) { }

        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited) process.Kill();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException) { }
    }
}
