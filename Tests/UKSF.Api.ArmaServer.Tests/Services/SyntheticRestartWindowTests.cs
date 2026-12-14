using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticRestartWindowTests : SyntheticRestartFixture
{
    private readonly ConcurrentQueue<DevRunStatus> _statuses = new();
    private readonly DomainDevRun _row = new() { Id = "id", Status = DevRunStatus.Running };

    public SyntheticRestartWindowTests()
    {
        _devRuns.Setup(x => x.GetSingle(It.IsAny<Func<DomainDevRun, bool>>())).Returns(_row);
        _devRuns.Setup(x => x.Update(It.IsAny<string>(), It.IsAny<Expression<Func<DomainDevRun, DevRunStatus>>>(), It.IsAny<DevRunStatus>()))
                .Callback((string _, Expression<Func<DomainDevRun, DevRunStatus>> _, DevRunStatus status) =>
                    {
                        _row.Status = status;
                        _statuses.Enqueue(status);
                    }
                )
                .Returns(Task.CompletedTask);
    }

    public enum TerminalPath
    {
        Success,
        Timeout,
        DedicatedExitWithSurvivingHeadlessClient,
        OversizedResult
    }

    [Theory]
    [InlineData(TerminalPath.Success, DevRunStatus.Success)]
    [InlineData(TerminalPath.Timeout, DevRunStatus.FailedTimeout)]
    [InlineData(TerminalPath.DedicatedExitWithSurvivingHeadlessClient, DevRunStatus.FailedNoOutput)]
    [InlineData(TerminalPath.OversizedResult, DevRunStatus.FailedTooLarge)]
    public async Task DevRunRowTerminalBeforeItsProcessesExit_RestartRefusesBothTriggersUntilExitIsProved(TerminalPath path, DevRunStatus terminal)
    {
        DevRunLaunches();
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], path == TerminalPath.Timeout ? 1 : null).RunId;
        await sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);
        int[] survivors = path == TerminalPath.DedicatedExitWithSurvivingHeadlessClient
            ? [HeadlessClient.ProcessId]
            : [Dedicated.ProcessId, HeadlessClient.ProcessId];

        switch (path)
        {
            case TerminalPath.Success:                                  await sut.FinishAsync(runId); break;
            case TerminalPath.DedicatedExitWithSurvivingHeadlessClient: Exit(Dedicated.ProcessId); break;
            case TerminalPath.OversizedResult:                          await sut.AppendResultAsync(runId, new string('x', 15 * 1_048_576)); break;
        }

        await WaitUntilAsync(() => _statuses.Contains(terminal));
        StopApi();
        _occupancy.Records.Should().ContainSingle().Which.Processes.Should().BeEquivalentTo([Dedicated, HeadlessClient]);

        var api = await RestartAsync();

        await ExpectRefusedUntilExit(api, survivors);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Exactly(survivors.Length));
    }

    [Fact]
    public async Task StoppedAfterTheDedicatedSpawnBeforeRegistration_RestartFindsItByMarker()
    {
        DevRunLaunches(StopPoint.AfterDedicatedSpawn);
        DevRuns().Trigger("diag_log 1;", [], null).Outcome.Should().Be(DevRunTriggerOutcome.Started);
        _gate.CurrentRunId.Should().Be(FirstRunId);
        _occupancy.Records.Should()
                  .ContainSingle()
                  .Which.Should()
                  .BeEquivalentTo(new { Marker = DevRunLauncher.ProfileName(FirstRunId), Processes = Array.Empty<TrackedProcess>() });

        var api = await RestartAsync();

        await ExpectRefusedUntilExit(api, Dedicated.ProcessId);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
    }

    [Fact]
    public async Task StoppedAfterTheFirstHeadlessClientSpawnBeforeRegistration_RestartFindsItByMarker()
    {
        DevRunLaunches(StopPoint.AfterHeadlessClientSpawn);
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null).RunId;
        await sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);
        Exit(Dedicated.ProcessId);
        _occupancy.Records.Should().ContainSingle().Which.Processes.Should().BeEquivalentTo([Dedicated]);

        var api = await RestartAsync();

        await ExpectRefusedUntilExit(api, HeadlessClient.ProcessId);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
    }

    [Fact]
    public async Task StoppedAfterTheExportSpawnBeforeRegistration_RestartFindsItByMarker()
    {
        ExportLaunches(StopPoint.AfterExportSpawn);
        _exports.Setup(x => x.GetSingle(It.IsAny<Func<DomainGameDataExport, bool>>()))
                .Returns(() => new DomainGameDataExport { RunId = FirstRunId, Status = GameDataExportStatus.Running });
        Exports().Trigger("5.0.0");
        _occupancy.Records.Should()
                  .ContainSingle()
                  .Which.Should()
                  .BeEquivalentTo(new { Marker = GameDataExportProcessLauncher.ProfileName(FirstRunId), Processes = Array.Empty<TrackedProcess>() });

        var api = await RestartAsync();

        await ExpectRefusedUntilExit(api, Export.ProcessId);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
        _exports.Verify(x => x.Replace(It.Is<DomainGameDataExport>(r => r.Status == GameDataExportStatus.FailedLaunch)), Times.Once);
    }
}
