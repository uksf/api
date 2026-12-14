using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticRunLifecycleTests : SyntheticSlotFixture
{
    private static readonly TrackedProcess Dedicated = new(10, DateTime.UnixEpoch, "test-boot", 100);
    private static readonly TrackedProcess HeadlessClient = new(11, DateTime.UnixEpoch, "test-boot", 110);
    private static readonly TrackedProcess Export = new(4242, DateTime.UnixEpoch, "test-boot", 420);

    private bool DevRunStarts() => DevRuns().Trigger("diag_log 1;", [], null).Outcome == DevRunTriggerOutcome.Started;

    private bool ExportStarts() => Exports().Trigger("5.0.0").Outcome == TriggerOutcome.Started;

    private Task RecoverAsync() =>
        new SyntheticRunRecoveryStartup(_gate, _processes.Object, _devRuns.Object, _exports.Object, new Mock<IUksfLogger>().Object, 20).StartAsync(
            CancellationToken.None
        );

    private void Interrupted(DomainDevRun devRun = null, DomainGameDataExport export = null)
    {
        _devRuns.Setup(x => x.Get(It.IsAny<Func<DomainDevRun, bool>>())).Returns(devRun is null ? [] : [devRun]);
        _exports.Setup(x => x.Get(It.IsAny<Func<DomainGameDataExport, bool>>())).Returns(export is null ? [] : [export]);
        _exports.Setup(x => x.Replace(It.IsAny<DomainGameDataExport>())).Returns(Task.CompletedTask);
        _processes.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns(Process.GetCurrentProcess());
        LaunchDevRun(new SyntheticLaunchResult(new LaunchedProcess(20, null), "profile", "mission"));
        Sight(20, ProcessSight.Unreadable);
    }

    private async Task ExpectBothTriggersRefusedUntilGone(int processId)
    {
        await Task.Delay(300);
        DevRunStarts().Should().BeFalse();
        ExportStarts().Should().BeFalse();
        Sight(processId, ProcessSight.Absent);
        await WaitForRelease();
        ExportStarts().Should().BeTrue();
    }

    [Fact]
    public async Task TimedOutExport_CopiesOnlyAfterExitAndHoldsTheSlotUntilItsTerminalWriteFinishes()
    {
        Sight(4242, ProcessSight.Present, Export);
        _processes.Setup(x => x.FindProcessById(4242)).Returns(Process.GetCurrentProcess());
        _exportLauncher.Setup(x => x.Launch("5.0.0")).Returns(new GameDataExportLaunchResult(4242, ExportOutput, "config_*", "s*", "r*", Export));
        Directory.CreateDirectory(ExportOutput);
        await File.WriteAllTextAsync(Path.Combine(ExportOutput, "config_2.20.cpp"), new string('x', 2048) + "\n};");
        var heldWrite = new TaskCompletionSource();
        _exports.Setup(x => x.Replace(It.Is<DomainGameDataExport>(r => r.ModpackVersion == "5.0.0"))).Returns(heldWrite.Task);
        var sut = Exports(1);
        sut.Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);

        await Task.Delay(1800);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.AtLeastOnce);
        File.Exists(Path.Combine(ExportDestination, "config_5.0.0.cpp")).Should().BeFalse();
        sut.Trigger("5.1.0").Outcome.Should().Be(TriggerOutcome.AlreadyRunning);

        Sight(4242, ProcessSight.Absent);
        await Task.Delay(300);
        File.Exists(Path.Combine(ExportDestination, "config_5.0.0.cpp")).Should().BeTrue();
        sut.Trigger("5.1.0").Outcome.Should().Be(TriggerOutcome.AlreadyRunning);

        Sight(4242, ProcessSight.Present, Export);
        heldWrite.SetResult();
        await WaitForRelease();
        var next = sut.Trigger("5.1.0");
        next.Outcome.Should().Be(TriggerOutcome.Started);
        await Task.Delay(100);
        sut.GetStatus().Should().BeEquivalentTo(new { next.RunId, Status = GameDataExportStatus.Running });

        Sight(4242, ProcessSight.Absent);
        await WaitForRelease();
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task InterruptedDevRunWithASurvivingHeadlessClient_RefusesBothTriggersUntilTheClientIsGone(bool readable, int signals)
    {
        Interrupted(
            new DomainDevRun
            {
                Id = "dev",
                RunId = "old",
                Status = DevRunStatus.Running,
                Processes = [Dedicated, HeadlessClient]
            }
        );
        Sight(11, readable ? ProcessSight.Present : ProcessSight.Unreadable, HeadlessClient);

        await RecoverAsync();

        await ExpectBothTriggersRefusedUntilGone(11);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Exactly(signals));
        _devRuns.Verify(x => x.Update("dev", It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedLaunch), Times.Once);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task InterruptedExportWithASurvivingProcess_RefusesBothTriggersUntilItIsGone(bool readable, int signals)
    {
        var record = new DomainGameDataExport
        {
            ModpackVersion = "5.0.0",
            Status = GameDataExportStatus.Running,
            Processes = [Export]
        };
        Interrupted(export: record);
        Sight(4242, readable ? ProcessSight.Present : ProcessSight.Unreadable, Export);

        await RecoverAsync();

        await Task.Delay(300);
        _exports.Verify(x => x.Replace(record), Times.Never);
        await ExpectBothTriggersRefusedUntilGone(4242);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Exactly(signals));
        record.Status.Should().Be(GameDataExportStatus.FailedLaunch);
    }

    [Fact]
    public async Task NoInterruptedRun_LeavesTheSlotFree()
    {
        Interrupted();

        await RecoverAsync();

        _gate.CurrentRunId.Should().BeNull();
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
