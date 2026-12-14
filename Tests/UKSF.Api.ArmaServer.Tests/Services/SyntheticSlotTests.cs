using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Models.Domain;
using UKSF.Api.Core.Processes;
using UKSF.Api.Core.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticSlotTests
{
    private readonly ArmaSyntheticLaunchGate _gate = new();
    private readonly Mock<IProcessUtilities> _processes = new();
    private readonly Dictionary<int, ProcessSighting> _sightings = [];
    private readonly Mock<IDevRunLauncher> _devLauncher = new();
    private readonly Mock<IDevRunsContext> _devRuns = new();

    public SyntheticSlotTests()
    {
        OwnedProcesses.SightingReader.Value = processId =>
        {
            lock (_sightings)
            {
                return _sightings.GetValueOrDefault(processId, new ProcessSighting(ProcessSight.Absent));
            }
        };
        _devLauncher.Setup(x => x.CleanUpPreviousRuns()).Returns([]);
        _devRuns.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, object>>>(), It.IsAny<object>())).Returns(Task.CompletedTask);
        _devRuns.Setup(x => x.GetSingle(It.IsAny<Func<DomainDevRun, bool>>())).Returns(new DomainDevRun { Id = "id", Status = DevRunStatus.Running });
    }

    private void Sight(int processId, ProcessSight sight, TrackedProcess identity = null)
    {
        lock (_sightings)
        {
            _sightings[processId] = new ProcessSighting(sight, identity?.StartedAt, identity?.BootId, identity?.StartTicks);
        }
    }

    private DevRunService DevRuns() =>
        new(_devLauncher.Object, _devRuns.Object, _processes.Object, _gate, new Mock<IVariablesService>().Object, new Mock<IUksfLogger>().Object, 20, 30);

    private async Task ExpectSlotHeldThenReleasedAfterExit(Func<bool> triggerAgain, params int[] processIds)
    {
        await Task.Delay(300);
        triggerAgain().Should().BeFalse();
        foreach (var processId in processIds) Sight(processId, ProcessSight.Absent);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_gate.CurrentRunId is not null && DateTime.UtcNow < deadline) await Task.Delay(20);
        triggerAgain().Should().BeTrue();
    }

    [Fact]
    public async Task DevRunWhoseDedicatedIdentityIsUnreadable_HoldsTheSlotUntilItsPidIsGone()
    {
        Sight(4321, ProcessSight.Unreadable);
        _devLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<int>()))
                    .Returns(new SyntheticLaunchResult(new LaunchedProcess(4321, null), "profile", "mission"));
        var sut = DevRuns();

        sut.Trigger("diag_log 1;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("diag_log 1;", [], null).Outcome == DevRunTriggerOutcome.Started, 4321);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task DevRunWhoseDeferredHeadlessClientIsUnreadable_HoldsTheSlotUntilItsPidIsGone()
    {
        var dedicated = TestProcess.Launched(10);
        Sight(10, ProcessSight.Present, dedicated.Tracked);
        Sight(11, ProcessSight.Unreadable);
        var serverAlive = true;
        _processes.Setup(x => x.IsProcessAlive(10)).Returns(() => serverAlive);
        _processes.Setup(x => x.LaunchManagedProcess("exe", "hc", ProcessPriorityClass.Normal, It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(11);
        _devLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<int>()))
                    .Returns(
                        new SyntheticLaunchResult(
                            dedicated,
                            "profile",
                            "mission",
                            TelemetryLaunch.Without("s", "exe"),
                            [new ProcessLaunch("exe", "hc", "hc-0")]
                        )
                    );
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null, null, 1).RunId;
        await sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);

        Sight(10, ProcessSight.Absent);
        serverAlive = false;

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("diag_log 1;", [], null).Outcome == DevRunTriggerOutcome.Started, 11);
    }

    [Fact]
    public async Task RepeatedDevRunCompletionAfterAFailedSignal_KeepsTheSlotUntilExitIsProven()
    {
        var dedicated = TestProcess.Launched(4321);
        Sight(4321, ProcessSight.Present, dedicated.Tracked);
        var alive = true;
        _processes.Setup(x => x.IsProcessAlive(4321)).Returns(() => alive);
        _processes.Setup(x => x.FindProcessById(4321)).Returns(Process.GetCurrentProcess());
        _processes.Setup(x => x.KillProcess(It.IsAny<Process>())).Throws(new Win32Exception(5));
        _devLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<int>()))
                    .Returns(new SyntheticLaunchResult(dedicated, "profile", "mission"));
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null).RunId;

        await sut.FinishAsync(runId);
        await sut.FinishAsync(runId);

        _gate.CurrentRunId.Should().Be(runId);
        alive = false;
        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("diag_log 1;", [], null).Outcome == DevRunTriggerOutcome.Started, 4321);
    }

    [Fact]
    public async Task GameDataExportWhoseIdentityIsUnreadable_HoldsTheSlotUntilItsPidIsGone()
    {
        Sight(4242, ProcessSight.Unreadable);
        var launcher = new Mock<IGameDataExportProcessLauncher>();
        launcher.Setup(x => x.Launch(It.IsAny<string>()))
                .Returns(new GameDataExportLaunchResult(4242, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), "c*", "s*", "r*"));
        var variables = new Mock<IVariablesService>();
        variables.Setup(x => x.GetVariable(It.IsAny<string>())).Returns(new DomainVariableItem { Item = Path.GetTempPath() });
        var exports = new Mock<IGameDataExportsContext>();
        var sut = new GameDataExportService(
            launcher.Object,
            exports.Object,
            _processes.Object,
            variables.Object,
            new Mock<IUksfLogger>().Object,
            _gate,
            20,
            30
        );

        sut.Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("5.0.0").Outcome == TriggerOutcome.Started, 4242);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
