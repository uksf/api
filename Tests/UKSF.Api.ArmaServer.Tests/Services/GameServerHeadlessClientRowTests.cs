using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Exceptions;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

[Collection("telemetry-spool")]
public sealed class GameServerHeadlessClientRowTests : GameServerProcessManagerTestBase, IDisposable
{
    private static readonly TrackedProcess Survivor = new(5002, new DateTime(2026, 12, 1, 7, 0, 1, DateTimeKind.Utc), "boot-a", 101);
    private static readonly TrackedProcess Replaced = new(5003, new DateTime(2026, 12, 1, 7, 0, 2, DateTimeKind.Utc), "boot-a", 102);
    private static readonly TrackedProcess Unreadable = new(5004, new DateTime(2026, 12, 1, 7, 0, 3, DateTimeKind.Utc), "boot-a", 103);
    private readonly Dictionary<int, ProcessSighting> _sightings = [];
    private readonly List<int> _signalled = [];
    private readonly Dictionary<Process, int> _opened = [];
    private readonly TempDirectory _temp = new("uksf-hc-row");

    private readonly DomainGameServer _server = new()
    {
        Id = "s1",
        Name = "Alpha",
        Status = new GameServerStatus()
    };

    public GameServerHeadlessClientRowTests()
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
        _mockProcessUtilities.Setup(x => x.FindProcessById(It.IsAny<int>()))
                             .Returns<int>(processId =>
                                 {
                                     var process = TestProcess.Exited();
                                     _opened[process] = processId;
                                     return process;
                                 }
                             );
        _mockProcessUtilities.Setup(x => x.KillProcess(It.IsAny<Process>()))
                             .Callback<Process>(process =>
                                 {
                                     _signalled.Add(_opened[process]);
                                     Sight(_opened[process], ProcessSight.Absent);
                                 }
                             );
        var executable = Path.Combine(_temp, "arma3server_x64");
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(_server)).Returns(executable);
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(_server)).Returns(Path.Combine(_temp, "server.cfg"));
        _mockHelpers.Setup(x => x.FormatGameServerLaunchArguments(_server)).Returns("-port=2302");
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        executable,
                                        It.IsAny<string>(),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns(1234);
    }

    private void Sight(int processId, ProcessSight sight, TrackedProcess identity = null)
    {
        lock (_sightings)
        {
            _sightings[processId] = new ProcessSighting(sight, identity?.StartedAt, identity?.BootId, identity?.StartTicks);
        }
    }

    private void HideRowsFromTheMonitor() => _mockContext.Setup(x => x.Get()).Returns(() => []);

    private Func<Task> Launch() => () => _sut.LaunchServerAsync(_server, null, "tester", 1);

    private void ExpectNoLaunch() =>
        _mockProcessUtilities.Verify(
            x => x.LaunchManagedProcess(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ProcessPriorityClass>(),
                It.IsAny<IReadOnlyDictionary<string, string>>()
            ),
            Times.Never
        );

    [Fact]
    public async Task KillOfAHeadlessClientOnlyRow_SignalsOnlyTheMatchingClientAndRemovesItAfterExit()
    {
        Sight(Survivor.ProcessId, ProcessSight.Present, Survivor);
        Sight(Replaced.ProcessId, ProcessSight.Present, TestProcess.Reused(Replaced));
        Sight(Unreadable.ProcessId, ProcessSight.Unreadable);
        _server.HeadlessClients = [Survivor, Replaced, Unreadable];

        await _sut.KillServerAsync(_server);

        _signalled.Should().Equal(Survivor.ProcessId);
        _server.HeadlessClients.Should().Equal(Unreadable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LaunchOverASurvivingHeadlessClient_IsRefusedUntilItIsProvenGone(bool readable)
    {
        HideRowsFromTheMonitor();
        Sight(Survivor.ProcessId, readable ? ProcessSight.Present : ProcessSight.Unreadable, Survivor);
        _server.HeadlessClients = [Survivor];

        await Launch().Should().ThrowAsync<BadRequestException>();
        ExpectNoLaunch();
        _server.HeadlessClients.Should().Equal(Survivor);

        Sight(Survivor.ProcessId, ProcessSight.Absent);
        await Launch().Should().NotThrowAsync();

        _server.ProcessId.Should().Be(1234);
        _server.HeadlessClients.Should().BeEmpty();
        _signalled.Should().BeEmpty();
    }

    public void Dispose() => _temp.Dispose();
}
