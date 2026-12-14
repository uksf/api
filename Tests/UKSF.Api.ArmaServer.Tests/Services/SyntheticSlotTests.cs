using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticSlotTests : SyntheticSlotFixture
{
    [Fact]
    public async Task DevRunWhoseDedicatedIdentityIsUnreadable_HoldsTheSlotUntilItsPidIsGone()
    {
        Sight(4321, ProcessSight.Unreadable);
        LaunchDevRun(new SyntheticLaunchResult(new LaunchedProcess(4321, null), "profile", "mission"));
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
        _processes.Setup(x => x.LaunchManagedProcess("exe", "hc", ProcessPriorityClass.Normal, It.IsAny<IReadOnlyDictionary<string, string>>())).Returns(11);
        LaunchDevRun(new SyntheticLaunchResult(dedicated, "profile", "mission", TelemetryLaunch.Without("s", "exe"), [new ProcessLaunch("exe", "hc", "hc-0")]));
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null, null, 1).RunId;
        await sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);

        Sight(10, ProcessSight.Absent);

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("diag_log 1;", [], null).Outcome == DevRunTriggerOutcome.Started, 11);
    }

    [Fact]
    public async Task RepeatedDevRunCompletionAfterAFailedSignal_KeepsTheSlotUntilExitIsProven()
    {
        var dedicated = TestProcess.Launched(4321);
        Sight(4321, ProcessSight.Present, dedicated.Tracked);
        _processes.Setup(x => x.FindProcessById(4321)).Returns(Process.GetCurrentProcess());
        _processes.Setup(x => x.KillProcess(It.IsAny<Process>())).Throws(new Win32Exception(5));
        LaunchDevRun(new SyntheticLaunchResult(dedicated, "profile", "mission"));
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null).RunId;

        await sut.FinishAsync(runId);
        await sut.FinishAsync(runId);

        _gate.CurrentRunId.Should().Be(runId);
        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("diag_log 1;", [], null).Outcome == DevRunTriggerOutcome.Started, 4321);
    }

    [Fact]
    public async Task GameDataExportWhoseIdentityIsUnreadable_HoldsTheSlotUntilItsPidIsGone()
    {
        Sight(4242, ProcessSight.Unreadable);
        var sut = Exports();

        sut.Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("5.0.0").Outcome == TriggerOutcome.Started, 4242);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
