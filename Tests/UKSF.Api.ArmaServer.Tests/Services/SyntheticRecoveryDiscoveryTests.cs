using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core.Processes;
using UKSF.Api.Tests.Common;
using Xunit;

namespace UKSF.Api.ArmaServer.Tests.Services;

public sealed class SyntheticRecoveryDiscoveryTests : SyntheticRestartFixture
{
    private const string LegacyRunId = "0ld5ca1e-0000-0000-0000-000000000000";
    private readonly TempDirectory _proc = new("uksf-proc");

    public override void Dispose()
    {
        _proc.Dispose();
        base.Dispose();
    }

    private void ProcEntry(int processId, string commandLine)
    {
        var directory = _proc.Combine(processId.ToString());
        if (Directory.Exists(directory)) Directory.Delete(directory, true);
        Directory.CreateDirectory(directory);
        if (commandLine is null) Directory.CreateDirectory(Path.Combine(directory, "cmdline"));
        else File.WriteAllText(Path.Combine(directory, "cmdline"), commandLine.Replace(' ', '\0'));
    }

    private Task<RestartedApi> RestartReadingProc() => RestartAsync(() => LinuxProcesses.GetProcessesWithCommandLine("arma3server", _proc));

    [Fact]
    public async Task UnregisteredSurvivorWhoseEntryCannotBeRead_KeepsAdmissionClosedUntilItIsReadAndHasExited()
    {
        DevRunLaunches(StopPoint.AfterDedicatedSpawn);
        DevRuns().Trigger("diag_log 1;", [], null);
        ProcEntry(Dedicated.ProcessId, null);

        var api = await RestartReadingProc();

        await RecoveryLoggedError(api);
        DevRunTrigger(api).Should().Be(DevRunTriggerOutcome.Unavailable);
        ExportTrigger(api).Should().Be(TriggerOutcome.Unavailable);
        _occupancy.Records.Should().ContainSingle();
        ProcEntry(Dedicated.ProcessId, $"/srv/arma3server_x64 -profiles=/p/{DevRunLauncher.ProfileName(FirstRunId)}");
        await RecoveryHoldsSurvivors(api);
        ExpectBothTriggersRefused(api);
        Directory.Delete(_proc.Combine(Dedicated.ProcessId.ToString()), true);
        Exit(Dedicated.ProcessId);
        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
    }

    [Fact]
    public async Task EntryThatVanishedDuringTheScan_DoesNotHoldAdmission()
    {
        Directory.CreateDirectory(_proc.Combine("77"));
        ProcEntry(78, "/srv/arma3server_x64 -profiles=/p/Main");

        var api = await RestartReadingProc();

        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
        api.Logger.Verify(x => x.LogError(It.IsAny<Exception>()), Times.Never);
    }

    [Fact]
    public async Task RecordedPidReusedByALiveHeadlessClientOfTheSameRun_HoldsAdmissionUntilTheLiveIncarnationExits()
    {
        DevRunLaunches();
        var sut = DevRuns();
        var runId = sut.Trigger("diag_log 1;", [], null).RunId;
        await sut.AppendLogAsync(runId, DevRunLauncher.MissionRunningLogLine);
        StopApi();
        _occupancy.Records.Should().ContainSingle().Which.Processes.Should().Contain(HeadlessClient);
        Exit(Dedicated.ProcessId);
        Live(HeadlessClient with { StartTicks = 111 }, DevRunCommandLine(runId, "hc2"));

        var api = await RestartAsync();

        await ExpectRefusedUntilExit(api, HeadlessClient.ProcessId);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstStartWithoutAnOccupancyRecord_AdoptsALiveLegacyRun(bool devRun)
    {
        if (devRun)
        {
            Live(Dedicated, DevRunCommandLine(LegacyRunId));
            Live(HeadlessClient, DevRunCommandLine(LegacyRunId, "hc1"));
        }
        else
        {
            Live(Export, ExportCommandLine(LegacyRunId));
        }

        Live(new TrackedProcess(500, DateTime.UnixEpoch, "test-boot", 500), "arma3server_x64 -profiles=/p/Main");

        var api = await RestartAsync();

        _occupancy.Records.Should().BeEmpty();
        await ExpectRefusedUntilExit(api, devRun ? [Dedicated.ProcessId, HeadlessClient.ProcessId] : [Export.ProcessId]);
        api.Processes.Verify(x => x.KillProcess(It.IsAny<Process>()), Times.Exactly(devRun ? 2 : 1));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstStartWithoutAnOccupancyRecord_AdoptsALiveLegacyUnitBeforeItsProcessExists(bool devRun)
    {
        LaunchInUnits();
        ExportLaunches();
        var marker = devRun ? DevRunLauncher.ProfileName(LegacyRunId) : GameDataExportProcessLauncher.ProfileName(LegacyRunId);
        File.WriteAllText(Path.Combine(_systemctl.SpecDirectory, "legacy"), $"/srv\0/p/x.rpt\0/srv/arma3server_x64\0-profiles=/p/{marker}\0");
        File.WriteAllText(Path.Combine(_systemctl.SpecDirectory, "server"), "/srv\0/p/x.rpt\0/srv/arma3server_x64\0-profiles=/p/Main\0");
        _systemctl.Set("uksf-arma@legacy.service", FakeUnitState.Activating);
        _systemctl.Set("uksf-arma@server.service", FakeUnitState.Active);
        _systemctl.StopsTakeEffect = false;

        var api = await RestartAsync();

        await RecoveryHoldsSurvivors(api);
        _systemctl.Stops.Should().Equal("uksf-arma@legacy.service");
        ExpectBothTriggersRefused(api);
        _systemctl.Set("uksf-arma@legacy.service", FakeUnitState.Inactive);
        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
        _systemctl.StateOf("uksf-arma@server.service").Should().Be(FakeUnitState.Active);
    }
}
