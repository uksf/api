using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticRunLifecycleTests : SyntheticRestartFixture
{
    [Fact]
    public async Task TimedOutExport_CopiesOnlyAfterExitAndHoldsTheSlotUntilItsTerminalWriteFinishes()
    {
        Sight(4242, ProcessSight.Present, Export);
        _processes.Setup(x => x.FindProcessById(4242)).Returns(Process.GetCurrentProcess());
        _exportLauncher.Setup(x => x.Launch(It.IsAny<string>(), "5.0.0"))
                       .Returns(new GameDataExportLaunchResult(4242, ExportOutput, "config_*", "s*", "r*", Export));
        Directory.CreateDirectory(ExportOutput);
        await File.WriteAllTextAsync(Path.Combine(ExportOutput, "config_2.20.cpp"), new string('x', 2048) + "\n};");
        var heldWrite = new TaskCompletionSource();
        _exports.Setup(x => x.Replace(It.Is<DomainGameDataExport>(r => r.ModpackVersion == "5.0.0"))).Returns(heldWrite.Task);
        var sut = Exports(1);
        sut.Trigger("5.0.0").Outcome.Should().Be(TriggerOutcome.Started);

        await WaitUntilAsync(() => _processes.Invocations.ToArray().Any(x => x.Method.Name == nameof(IProcessUtilities.KillProcess)));
        await ProbedAgain(4242);
        File.Exists(Path.Combine(ExportDestination, "config_5.0.0.cpp")).Should().BeFalse();
        sut.Trigger("5.1.0").Outcome.Should().Be(TriggerOutcome.AlreadyRunning);

        Sight(4242, ProcessSight.Absent);
        await WaitUntilAsync(() => File.Exists(Path.Combine(ExportDestination, "config_5.0.0.cpp")));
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
        DevRunLaunches();
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null).RunId;
        await sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);
        StopApi();
        Exit(Dedicated.ProcessId);
        Live(HeadlessClient, DevRunCommandLine(runId, "hc1"), readable ? ProcessSight.Present : ProcessSight.Unreadable);

        var api = await RestartAsync();

        await ExpectRefusedUntilExit(api, HeadlessClient.ProcessId);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Exactly(signals));
        _devRuns.Verify(x => x.Update("id", It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), DevRunStatus.FailedLaunch), Times.Once);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task InterruptedExportWithASurvivingProcess_RefusesBothTriggersUntilItIsGone(bool readable, int signals)
    {
        var record = new DomainGameDataExport { ModpackVersion = "5.0.0", Status = GameDataExportStatus.Running };
        _exports.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameDataExport, bool>>())).Returns(record);
        ExportLaunches();
        Exports().Trigger("5.0.0");
        StopApi();
        Live(Export, ExportCommandLine(FirstRunId), readable ? ProcessSight.Present : ProcessSight.Unreadable);

        var api = await RestartAsync();

        await RecoveryHoldsSurvivors(api);
        record.Status.Should().Be(GameDataExportStatus.Running);
        await ExpectRefusedUntilExit(api, Export.ProcessId);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Exactly(signals));
        record.Status.Should().Be(GameDataExportStatus.FailedLaunch);
    }

    [Fact]
    public async Task NoOccupancyRecord_OpensTheGateWithoutSignalling()
    {
        var api = await RestartAsync();

        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
