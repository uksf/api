using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public partial class DevRunServiceTests
{
    private readonly TaskCompletionSource _gateReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string _heldRun;

    [Fact]
    public async Task FinishAsync_SignalsTheTrackedProcess_ReleasesTheGate_AndTheNextRunStarts()
    {
        var live = TestProcess.Sight(TestProcess.Launched(4321).Tracked);
        _processUtilities.Setup(x => x.FindProcessById(4321)).Callback(() => live.Exit(4321)).Returns((System.Diagnostics.Process)null);
        var sut = StartedOnAHeldGate();
        var first = sut.Trigger("diag_log 1;", ["@mod"], null);
        sut.Trigger("diag_log 2;", ["@mod"], null).Outcome.Should().Be(DevRunTriggerOutcome.AlreadyRunning);

        await sut.FinishAsync(first.RunId);
        await _gateReleased.Task.WaitAsync(TimeSpan.FromSeconds(10));

        _processUtilities.Verify(x => x.FindProcessById(4321), Times.Once);
        sut.Trigger("diag_log 3;", ["@mod"], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
    }

    [Fact]
    public async Task FinishAsync_WhenTheTrackedPidWasReused_ReleasesTheGateWithoutSignallingTheStranger()
    {
        TestProcess.Sight(TestProcess.Reused(TestProcess.Launched(4321).Tracked));
        var sut = StartedOnAHeldGate();
        var first = sut.Trigger("diag_log 1;", ["@mod"], null);

        await sut.FinishAsync(first.RunId);
        await _gateReleased.Task.WaitAsync(TimeSpan.FromSeconds(10));

        _processUtilities.Verify(x => x.KillProcess(It.IsAny<System.Diagnostics.Process>()), Times.Never);
        sut.Trigger("diag_log 2;", ["@mod"], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
    }

    private DevRunService StartedOnAHeldGate()
    {
        _launcher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>()))
                 .Returns(new SyntheticLaunchResult(TestProcess.Launched(4321), "profile", "mission"));
        _gate.Setup(x => x.TryAcquire(It.IsAny<string>(), It.IsAny<Action>()))
             .Returns((string runId, Action launch) =>
                 {
                     lock (_gateReleased)
                     {
                         if (_heldRun is not null) return SyntheticAdmission.Busy;
                         _heldRun = runId;
                     }

                     launch();
                     return SyntheticAdmission.Acquired;
                 }
             );
        _gate.Setup(x => x.Release(It.IsAny<string>()))
             .Callback((string runId) =>
                 {
                     lock (_gateReleased)
                     {
                         if (_heldRun == runId) _heldRun = null;
                     }

                     _gateReleased.TrySetResult();
                 }
             );
        return BuildService(pollMs: 50, timeoutSeconds: 60);
    }
}
