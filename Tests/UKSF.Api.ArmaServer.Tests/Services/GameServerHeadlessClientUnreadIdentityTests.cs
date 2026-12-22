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
public sealed class GameServerHeadlessClientUnreadIdentityTests : GameServerProcessManagerTestBase, IDisposable
{
    private const int DedicatedPid = 6100;
    private const int HeadlessPid = 6101;
    private static readonly TrackedProcess Dedicated = new(DedicatedPid, new DateTime(2026, 12, 1, 7, 0, 1, DateTimeKind.Utc), "boot-a", 201);
    private readonly Dictionary<int, ProcessSighting> _sightings = [];
    private readonly List<int> _signalled = [];
    private readonly Dictionary<Process, int> _opened = [];
    private readonly TempDirectory _temp = new("uksf-hc-unread");
    private int _headlessLaunchPid = HeadlessPid;

    private readonly DomainGameServer _server = new()
    {
        Id = "s1",
        Name = "Alpha",
        NumberHeadlessClients = 1,
        Status = new GameServerStatus()
    };

    public GameServerHeadlessClientUnreadIdentityTests()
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
        _mockProcessUtilities.Setup(x => x.KillProcess(It.IsAny<Process>())).Callback<Process>(process => _signalled.Add(_opened[process]));
        var executable = Path.Combine(_temp, "arma3server_x64");
        _mockHelpers.Setup(x => x.GetGameServerExecutablePath(_server)).Returns(executable);
        _mockHelpers.Setup(x => x.GetGameServerConfigPath(_server)).Returns(Path.Combine(_temp, "server.cfg"));
        _mockHelpers.Setup(x => x.FormatGameServerLaunchArguments(_server)).Returns("-port=2302");
        _mockHelpers.Setup(x => x.FormatHeadlessClientLaunchArguments(_server, 0)).Returns("-client");
        _mockProcessUtilities.Setup(x => x.LaunchManagedProcess(
                                        executable,
                                        It.IsAny<string>(),
                                        ProcessPriorityClass.AboveNormal,
                                        It.IsAny<IReadOnlyDictionary<string, string>>()
                                    )
                             )
                             .Returns<string, string, ProcessPriorityClass, IReadOnlyDictionary<string, string>>((_, arguments, _, _) =>
                                 {
                                     if (!arguments.StartsWith("-client")) return DedicatedPid;
                                     Sight(_headlessLaunchPid, ProcessSight.Unreadable);
                                     return _headlessLaunchPid;
                                 }
                             );
    }

    private void Sight(int processId, ProcessSight sight, TrackedProcess identity = null)
    {
        lock (_sightings)
        {
            _sightings[processId] = new ProcessSighting(sight, identity?.StartedAt, identity?.BootId, identity?.StartTicks);
        }
    }

    private Task Launch() => _sut.LaunchServerAsync(_server, null, "tester", 1);

    private async Task LaunchThenDedicatedExits()
    {
        Sight(DedicatedPid, ProcessSight.Present, Dedicated);
        await Launch();
        Sight(DedicatedPid, ProcessSight.Absent);
        await _sut.KillServerAsync(_server);
    }

    [Fact]
    public async Task HeadlessClientWithUnreadableIdentity_StaysRecordedUnsignalledAndBlocksRelaunchUntilItExits()
    {
        await LaunchThenDedicatedExits();

        _server.HeadlessClients.Should().Equal(new TrackedProcess(HeadlessPid, default));
        _signalled.Should().BeEmpty();
        await FluentActions.Awaiting(Launch).Should().ThrowAsync<BadRequestException>().WithMessage($"*headless client PID {HeadlessPid}*");

        Sight(HeadlessPid, ProcessSight.Absent);
        Sight(DedicatedPid, ProcessSight.Present, Dedicated);
        await FluentActions.Awaiting(Launch).Should().NotThrowAsync();
        _signalled.Should().BeEmpty();
    }

    [Fact]
    public async Task HeadlessClientLaunchWithNoPid_AddsNoHeadlessClient()
    {
        _headlessLaunchPid = 0;

        await LaunchThenDedicatedExits();

        _server.HeadlessClients.Should().BeEmpty();
        await FluentActions.Awaiting(Launch).Should().NotThrowAsync();
    }

    public void Dispose() => _temp.Dispose();
}
