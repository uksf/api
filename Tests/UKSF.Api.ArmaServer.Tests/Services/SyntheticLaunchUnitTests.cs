using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticLaunchUnitTests : SyntheticRestartFixture
{
    public enum Launch
    {
        Dedicated,
        FirstHeadlessClient,
        Export
    }

    public SyntheticLaunchUnitTests()
    {
        LaunchInUnits();
        DevRunLaunches();
        ExportLaunches();
    }

    private string _pausedUnit;

    private void PauseNextStartThenStopApi() =>
        _systemctl.OnStart = unit =>
        {
            _pausedUnit = unit;
            _systemctl.StartTimesOutAs = FakeUnitState.Queued;
            StopApi();
        };

    private async Task HandOffThenStopApi(Launch launch)
    {
        if (launch == Launch.Export)
        {
            PauseNextStartThenStopApi();
            FluentActions.Invoking(() => Exports().Trigger("5.0.0")).Should().Throw<TimeoutException>();
            return;
        }

        var sut = DevRuns();
        if (launch == Launch.Dedicated)
        {
            PauseNextStartThenStopApi();
            FluentActions.Invoking(() => sut.Trigger("diag_log 1;", [], null)).Should().Throw<TimeoutException>();
            return;
        }

        _systemctl.MainPid = Dedicated.ProcessId;
        _systemctl.OnStart = _ => Live(Dedicated, "arma3server_x64");
        var runId = sut.Trigger("diag_log 1;", [], null).RunId;
        PauseNextStartThenStopApi();
        await FluentActions.Awaiting(() => sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine)).Should().ThrowAsync<TimeoutException>();
        Exit(Dedicated.ProcessId);
    }

    private static TrackedProcess Survivor(Launch launch) =>
        launch switch
        {
            Launch.Dedicated => Dedicated,
            Launch.Export    => Export,
            _                => HeadlessClient
        };

    [Theory]
    [InlineData(Launch.Dedicated)]
    [InlineData(Launch.FirstHeadlessClient)]
    [InlineData(Launch.Export)]
    public async Task RestartWithALaunchHandedOffBeforeExec_RefusesUntilTheLaunchHasExecutedAndExited(Launch launch)
    {
        await HandOffThenStopApi(launch);
        _occupancy.Records.Should().ContainSingle().Which.Units.Should().Contain(_pausedUnit);
        _systemctl.StopsTakeEffect = false;

        var api = await RestartAsync();

        await RecoveryHoldsSurvivors(api);
        _systemctl.Stops.Should().Contain(_pausedUnit);
        ExpectBothTriggersRefused(api);
        _systemctl.Set(_pausedUnit, FakeUnitState.Active);
        Live(Survivor(launch), "arma3server_x64");
        ExpectBothTriggersRefused(api);
        foreach (var unit in _systemctl.Started) _systemctl.Set(unit, FakeUnitState.Inactive);
        Exit(Survivor(launch).ProcessId);
        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Theory]
    [InlineData(Launch.Dedicated)]
    [InlineData(Launch.FirstHeadlessClient)]
    [InlineData(Launch.Export)]
    public async Task RestartWithALaunchHandedOffBeforeExec_StopsTheQueuedJobAndThenAdmits(Launch launch)
    {
        await HandOffThenStopApi(launch);

        var api = await RestartAsync();

        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
        _systemctl.Stops.Should().Contain(_pausedUnit);
        _systemctl.StateOf(_pausedUnit).Should().Be(FakeUnitState.Inactive);
    }

    public static IEnumerable<object[]> AcceptedThenFailed() =>
    [
        [false, FakeUnitState.Queued, false],
        [false, FakeUnitState.Activating, false],
        [false, FakeUnitState.Active, true],
        [true, FakeUnitState.Queued, false],
        [true, FakeUnitState.Activating, false],
        [true, FakeUnitState.Active, true]
    ];

    [Theory]
    [MemberData(nameof(AcceptedThenFailed))]
    public async Task LaunchCallFailsAfterSystemdAcceptedIt_BothTriggersRefuseUntilTheUnitIsGone(bool export, FakeUnitState accepted, bool mainPidFails)
    {
        _systemctl.StopsTakeEffect = false;
        if (mainPidFails) _systemctl.MainPidFails = true;
        else _systemctl.StartTimesOutAs = accepted;

        Action trigger = export ? () => Exports().Trigger("5.0.0") : () => DevRuns().Trigger("diag_log 1;", [], null);
        trigger.Should().Throw<Exception>();

        var unit = _systemctl.Started.Should().ContainSingle().Subject;
        _systemctl.StateOf(unit).Should().Be(accepted);
        await WaitUntilAsync(() => _systemctl.Stops.Contains(unit));
        _systemctl.StartTimesOutAs = null;
        _systemctl.MainPidFails = false;
        DevRuns().Trigger("diag_log 1;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.AlreadyRunning);
        Exports().Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.AlreadyRunning);
        _systemctl.Started.Should().ContainSingle();

        _systemctl.Set(unit, FakeUnitState.Inactive);
        await WaitForRelease();
        Exports().Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);
    }

    [Fact]
    public async Task WithoutTheUnitTemplate_SyntheticTriggersRefuseToLaunchAndReleaseTheSlot()
    {
        _processes.Setup(x => x.Units).Returns(new LaunchUnits(_ => throw new InvalidOperationException("must not run"), _temp.Combine("missing")));

        FluentActions.Invoking(() => DevRuns().Trigger("diag_log 1;", [], null))
                     .Should()
                     .Throw<InvalidOperationException>()
                     .WithMessage("*uksf-arma@ unit template*");

        _devLauncher.Invocations.Where(x => x.Method.Name == nameof(IDevRunLauncher.Launch)).Should().BeEmpty();
        _processes.Verify(
            x => x.LaunchManagedProcess(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<ProcessPriorityClass>(),
                It.IsAny<IReadOnlyDictionary<string, string>>()
            ),
            Times.Never
        );
        await WaitForRelease();
        _gate.CurrentRunId.Should().BeNull();
        _occupancy.Records.Should().BeEmpty();
    }
}
