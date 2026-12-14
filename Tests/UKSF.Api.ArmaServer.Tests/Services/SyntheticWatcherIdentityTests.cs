using System;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticWatcherIdentityTests : SyntheticSlotFixture
{
    private static readonly TrackedProcess Replacement = new(0, DateTime.UnixEpoch, "test-boot", 99);

    [Fact]
    public async Task DevRunWhoseDedicatedPidIsReused_ReportsExitWithoutSignallingTheReplacement()
    {
        var dedicated = TestProcess.Launched(10);
        Sight(10, ProcessSight.Present, Replacement);
        _processes.Setup(x => x.FindProcessById(10)).Returns(Process.GetCurrentProcess());
        LaunchDevRun(new SyntheticLaunchResult(dedicated, "profile", "mission"));
        var sut = DevRuns();

        sut.Trigger("diag_log 1;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
        await WaitForRelease();

        _gate.CurrentRunId.Should().BeNull();
        _devRuns.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedNoOutput), Times.Once);
        _devRuns.Verify(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedTimeout), Times.Never);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task GameDataExportWhosePidIsReused_EvaluatesItsOutputWithoutSignallingTheReplacement()
    {
        Sight(4242, ProcessSight.Present, Replacement);
        _exportLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>()))
                       .Returns(
                           new GameDataExportLaunchResult(4242, "missing", "c*", "s*", "r*", new TrackedProcess(4242, DateTime.UnixEpoch, "test-boot", -1))
                       );
        _processes.Setup(x => x.FindProcessById(4242)).Returns(Process.GetCurrentProcess());
        GameDataExportStatus? finished = null;
        _exports.Setup(x => x.Replace(It.IsAny<DomainGameDataExport>())).Callback<DomainGameDataExport>(x => finished = x.Status).Returns(Task.CompletedTask);
        var sut = Exports();

        sut.Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);
        await WaitForRelease();

        _gate.CurrentRunId.Should().BeNull();
        finished.Should().Be(GameDataExportStatus.FailedNoOutput);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
