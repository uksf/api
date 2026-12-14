using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.ScheduledActions;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.ArmaServer.Telemetry;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.Tests.Services;

public abstract class SyntheticRestartFixture : SyntheticSlotFixture
{
    private readonly Dictionary<int, string> _commandLines = [];
    private readonly List<SyntheticRunRecoveryStartup> _recoveries = [];

    protected static readonly TrackedProcess Dedicated = new(10, DateTime.UnixEpoch, "test-boot", 100);
    protected static readonly TrackedProcess HeadlessClient = new(11, DateTime.UnixEpoch, "test-boot", 110);
    protected static readonly TrackedProcess Export = new(4242, DateTime.UnixEpoch, "test-boot", 420);

    public override void Dispose()
    {
        _recoveries.ForEach(x => x.Dispose());
        base.Dispose();
    }

    protected enum StopPoint
    {
        None,
        AfterDedicatedSpawn,
        AfterHeadlessClientSpawn,
        AfterExportSpawn
    }

    protected string FirstRunId { get; private set; }

    protected void DevRunLaunches(StopPoint stop = StopPoint.None)
    {
        var launches = 0;
        _devLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<string>(), It.IsAny<int>()))
                    .Returns((string runId, string _, IReadOnlyList<string> _, string _, int _) =>
                        {
                            if (launches++ > 0) return new SyntheticLaunchResult(new LaunchedProcess(9999, null), "profile", "mission");
                            FirstRunId = runId;
                            Live(Dedicated, DevRunCommandLine(runId));
                            if (stop == StopPoint.AfterDedicatedSpawn) StopApi();
                            return new SyntheticLaunchResult(
                                new LaunchedProcess(Dedicated.ProcessId, Dedicated),
                                "profile",
                                "mission",
                                TelemetryLaunch.Without("dev", "exe"),
                                [new ProcessLaunch("exe", "-client", "hc-0")]
                            );
                        }
                    );
        _processes.Setup(x => x.LaunchManagedProcess(
                             "exe",
                             It.IsAny<string>(),
                             It.IsAny<ProcessPriorityClass>(),
                             It.IsAny<IReadOnlyDictionary<string, string>>()
                         )
                  )
                  .Returns(() =>
                      {
                          Live(HeadlessClient, DevRunCommandLine(FirstRunId, "hc1"));
                          if (stop == StopPoint.AfterHeadlessClientSpawn) StopApi();
                          return HeadlessClient.ProcessId;
                      }
                  );
    }

    protected void ExportLaunches(StopPoint stop = StopPoint.None)
    {
        var launches = 0;
        _exportLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>()))
                       .Returns((string runId, string _) =>
                           {
                               if (launches++ > 0) return new GameDataExportLaunchResult(9999, ExportOutput, "c*", "s*", "r*");
                               FirstRunId = runId;
                               Live(Export, ExportCommandLine(runId));
                               if (stop == StopPoint.AfterExportSpawn) StopApi();
                               return new GameDataExportLaunchResult(Export.ProcessId, ExportOutput, "c*", "s*", "r*", Export);
                           }
                       );
    }

    protected sealed record RestartedApi(ArmaSyntheticLaunchGate Gate, Mock<IProcessUtilities> Processes, Mock<IUksfLogger> Logger);

    private protected void Live(TrackedProcess process, string commandLine, ProcessSight sight = ProcessSight.Present)
    {
        Sight(process.ProcessId, sight, process);
        lock (_commandLines) _commandLines[process.ProcessId] = commandLine;
    }

    protected void Exit(int processId)
    {
        Sight(processId, ProcessSight.Absent);
        lock (_commandLines) _commandLines.Remove(processId);
    }

    protected static string DevRunCommandLine(string runId, string profileSuffix = "") =>
        $"arma3server_x64 -server -profiles=\"/profiles/{DevRunLauncher.ProfileName(runId)}{profileSuffix}\"";

    protected static string ExportCommandLine(string runId) =>
        $"arma3server_x64 -server -profiles=\"/profiles/{GameDataExportProcessLauncher.ProfileName(runId)}\"";

    protected void StopApi() => _apiOccupancy.Stop();

    protected async Task<RestartedApi> RestartAsync(Func<IReadOnlyList<ProcessCommandLineInfo>> enumerate = null)
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns(Process.GetCurrentProcess());
        processes.Setup(x => x.GetProcessesWithCommandLine("arma3server")).Returns(enumerate ?? CommandLines);
        var logger = new Mock<IUksfLogger>();
        var gate = new ArmaSyntheticLaunchGate(_occupancy.View().Context, logger.Object, 20);
        var recovery = new SyntheticRunRecoveryStartup(gate, _occupancy.View().Context, processes.Object, _devRuns.Object, _exports.Object, logger.Object, 20);
        _recoveries.Add(recovery);
        await recovery.StartAsync(CancellationToken.None);
        return new RestartedApi(gate, processes, logger);
    }

    protected IReadOnlyList<ProcessCommandLineInfo> CommandLines()
    {
        lock (_commandLines) return _commandLines.Select(x => new ProcessCommandLineInfo(x.Key, x.Value)).ToList();
    }

    protected DevRunTriggerOutcome DevRunTrigger(RestartedApi api) => DevRuns(api.Gate, api.Processes.Object).Trigger("diag_log 1;", [], null).Outcome;

    protected TriggerOutcome ExportTrigger(RestartedApi api) => Exports(gate: api.Gate, processes: api.Processes.Object).Trigger("5.1.0").Outcome;

    protected async Task ExpectBothTriggersRefused(RestartedApi api)
    {
        await Task.Delay(300);
        DevRunTrigger(api).Should().NotBe(DevRunTriggerOutcome.Started);
        ExportTrigger(api).Should().NotBe(TriggerOutcome.Started);
    }

    protected async Task ExpectRefusedUntilExit(RestartedApi api, params int[] survivors)
    {
        var launches = _devLauncher.Invocations.Count + _exportLauncher.Invocations.Count;
        await ExpectBothTriggersRefused(api);
        (_devLauncher.Invocations.Count + _exportLauncher.Invocations.Count).Should().Be(launches);
        foreach (var processId in survivors) Exit(processId);
        await WaitUntilAsync(() => ExportTrigger(api) == TriggerOutcome.Started);
    }

    protected static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.Should().BeBefore(deadline);
            await Task.Delay(20);
        }
    }
}
