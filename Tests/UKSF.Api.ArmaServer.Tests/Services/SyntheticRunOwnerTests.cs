using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MongoDB.Driver;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticRunOwnerTests : SyntheticSlotFixture
{
    private const string Sqf = "diag_log 1;";

    private DevRunService DevRunWithHeadlessClients(params string[] arguments)
    {
        var dedicated = TestProcess.Launched(10);
        Sight(10, ProcessSight.Present, dedicated.Tracked);
        var pending = new List<ProcessLaunch>();
        for (var index = 0; index < arguments.Length; index++) pending.Add(new ProcessLaunch("exe", arguments[index], $"hc-{index}"));
        LaunchDevRun(new SyntheticLaunchResult(dedicated, "profile", "mission", TelemetryLaunch.Without("s", "exe"), pending));
        return DevRuns();
    }

    private void SpawnHeadlessClient(string arguments, Func<int> spawn) =>
        _processes.Setup(x => x.LaunchManagedProcess("exe", arguments, ProcessPriorityClass.Normal, It.IsAny<IReadOnlyDictionary<string, string>>()))
                  .Returns(spawn);

    private Func<bool> DevRunTrigger(DevRunService sut) => () => sut.Trigger(Sqf, [], null).Outcome == DevRunTriggerOutcome.Started;

    private async Task<(Task Spawning, SemaphoreSlim Resume)> PauseHeadlessClientSpawn(DevRunService sut, string runId)
    {
        var entered = new SemaphoreSlim(0);
        var resume = new SemaphoreSlim(0);
        SpawnHeadlessClient(
            "hc",
            () =>
            {
                entered.Release();
                resume.Wait();
                return 11;
            }
        );
        var spawning = Task.Run(() => sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine));
        (await entered.WaitAsync(TimeSpan.FromSeconds(10))).Should().BeTrue();
        return (spawning, resume);
    }

    [Fact]
    public async Task HeadlessClientSpawnPausedAcrossCompletion_HoldsTheSlotUntilThatClientIsGone()
    {
        Sight(11, ProcessSight.Unreadable);
        var sut = DevRunWithHeadlessClients("hc");
        var runId = sut.Trigger(Sqf, [], null, null, 1).RunId;
        var (spawning, resume) = await PauseHeadlessClientSpawn(sut, runId);

        await sut.FinishAsync(runId);
        Sight(10, ProcessSight.Absent);
        await Task.Delay(300);
        resume.Release();
        await spawning;

        await ExpectSlotHeldThenReleasedAfterExit(DevRunTrigger(sut), 11);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task HeadlessClientSpawnPausedAcrossTimeout_HoldsTheSlotUntilThatClientIsGone()
    {
        Sight(11, ProcessSight.Unreadable);
        var sut = DevRunWithHeadlessClients("hc");
        var runId = sut.Trigger(Sqf, [], 1, null, 1).RunId;
        var (spawning, resume) = await PauseHeadlessClientSpawn(sut, runId);

        await Task.Delay(1500);
        Sight(10, ProcessSight.Absent);
        await Task.Delay(300);
        resume.Release();
        await spawning;

        await ExpectSlotHeldThenReleasedAfterExit(DevRunTrigger(sut), 11);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task LiveFirstHeadlessClientAndThrowingSecond_HoldsTheSlotUntilTheFirstIsGone()
    {
        Sight(11, ProcessSight.Unreadable);
        var sut = DevRunWithHeadlessClients("hc1", "hc2");
        SpawnHeadlessClient("hc1", () => 11);
        SpawnHeadlessClient("hc2", () => throw new InvalidOperationException("spawn failed"));
        var runId = sut.Trigger(Sqf, [], null, null, 2).RunId;

        var append = () => sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);
        await append.Should().ThrowAsync<InvalidOperationException>();
        Sight(10, ProcessSight.Absent);

        await ExpectSlotHeldThenReleasedAfterExit(DevRunTrigger(sut), 11);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task DevRunProcessPersistenceFailingAfterSpawn_HoldsTheSlotUntilExitIsProven()
    {
        Sight(4321, ProcessSight.Unreadable);
        LaunchDevRun(new SyntheticLaunchResult(new LaunchedProcess(4321, null), "profile", "mission"));
        _devRuns.SetupSequence(x => x.Update(It.IsAny<string>(), It.IsAny<UpdateDefinition<DomainDevRun>>()))
                .ThrowsAsync(new MongoException("write failed"))
                .Returns(Task.CompletedTask);
        var sut = DevRuns();

        var trigger = () => sut.Trigger(Sqf, [], null);
        trigger.Should().Throw<MongoException>();

        await ExpectSlotHeldThenReleasedAfterExit(DevRunTrigger(sut), 4321);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }

    [Fact]
    public async Task GameDataExportInsertFailingAfterSpawn_HoldsTheSlotUntilExitIsProven()
    {
        Sight(4242, ProcessSight.Unreadable);
        _exports.SetupSequence(x => x.Add(It.IsAny<DomainGameDataExport>())).ThrowsAsync(new MongoException("insert failed")).Returns(Task.CompletedTask);
        var sut = Exports();

        var trigger = () => sut.Trigger("5.0.0");
        trigger.Should().Throw<MongoException>();

        await ExpectSlotHeldThenReleasedAfterExit(() => sut.Trigger("5.0.0").Outcome == TriggerOutcome.Started, 4242);
        _processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Never);
    }
}
