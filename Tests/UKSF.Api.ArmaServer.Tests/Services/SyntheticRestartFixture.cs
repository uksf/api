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
using UKSF.Api.Tests.Common;

namespace UKSF.Api.ArmaServer.Tests.Services;

public abstract class SyntheticRestartFixture : SyntheticSlotFixture
{
    private readonly Dictionary<int, string> _commandLines = [];
    private readonly List<SyntheticRunRecoveryStartup> _recoveries = [];
    private bool _units;
    private int _launches;
    private volatile bool _apiStopped;

    protected readonly FakeSystemctl _systemctl = new();

    protected static readonly TrackedProcess Dedicated = new(10, DateTime.UnixEpoch, "test-boot", 100);
    protected static readonly TrackedProcess HeadlessClient = new(11, DateTime.UnixEpoch, "test-boot", 110);
    protected static readonly TrackedProcess Export = new(4242, DateTime.UnixEpoch, "test-boot", 420);

    public override void Dispose()
    {
        _recoveries.ForEach(x => x.Dispose());
        _systemctl.Dispose();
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

    protected string Executable => _temp.Combine("arma3server_x64");

    protected void DevRunLaunches(StopPoint stop = StopPoint.None)
    {
        _devLauncher.Setup(x => x.Launch(
                               It.IsAny<string>(),
                               It.IsAny<string>(),
                               It.IsAny<IReadOnlyList<string>>(),
                               It.IsAny<string>(),
                               It.IsAny<int>(),
                               It.IsAny<string>()
                           )
                    )
                    .Returns((string runId, string _, IReadOnlyList<string> _, string _, int _, string unit) =>
                        {
                            if (Interlocked.Increment(ref _launches) > 1)
                                return new SyntheticLaunchResult(new LaunchedProcess(9999, null), "profile", "mission");
                            FirstRunId = runId;
                            var telemetry = TelemetryLaunch.Without("dev", Executable);
                            var server = _units
                                ? telemetry.Start(
                                    _processes.Object,
                                    Executable,
                                    ProfilesArgument(DevRunLauncher.ProfileName(runId)),
                                    ProcessPriorityClass.Normal,
                                    "dedi",
                                    unit
                                )
                                : Spawned(Dedicated, DevRunCommandLine(runId), stop == StopPoint.AfterDedicatedSpawn);
                            return new SyntheticLaunchResult(
                                server,
                                "profile",
                                "mission",
                                telemetry,
                                [new ProcessLaunch(Executable, ProfilesArgument(DevRunLauncher.ProfileName(runId) + "hc1"), "hc-0")]
                            );
                        }
                    );
        _processes.Setup(x => x.LaunchManagedProcess(
                             Executable,
                             It.IsAny<string>(),
                             It.IsAny<ProcessPriorityClass>(),
                             It.IsAny<IReadOnlyDictionary<string, string>>()
                         )
                  )
                  .Returns(() => Spawned(HeadlessClient, DevRunCommandLine(FirstRunId, "hc1"), stop == StopPoint.AfterHeadlessClientSpawn).ProcessId);
    }

    protected void ExportLaunches(StopPoint stop = StopPoint.None)
    {
        _exportLauncher.Setup(x => x.Launch(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
                       .Returns((string runId, string _, string unit) =>
                           {
                               if (Interlocked.Increment(ref _launches) > 1) return new GameDataExportLaunchResult(9999, ExportOutput, "c*", "s*", "r*");
                               FirstRunId = runId;
                               var server = _units
                                   ? TelemetryLaunch.Without("export", Executable)
                                                    .Start(
                                                        _processes.Object,
                                                        Executable,
                                                        ProfilesArgument(GameDataExportProcessLauncher.ProfileName(runId)),
                                                        ProcessPriorityClass.Normal,
                                                        "dedi",
                                                        unit
                                                    )
                                   : Spawned(Export, ExportCommandLine(runId), stop == StopPoint.AfterExportSpawn);
                               return new GameDataExportLaunchResult(server.ProcessId, ExportOutput, "c*", "s*", "r*", server.Tracked);
                           }
                       );
    }

    private LaunchedProcess Spawned(TrackedProcess process, string commandLine, bool stopApi)
    {
        Live(process, commandLine);
        if (stopApi) StopApi();
        return new LaunchedProcess(process.ProcessId, process);
    }

    private string ProfilesArgument(string profile) => $"-profiles=\"{_temp.Combine(profile)}\"";

    protected void LaunchInUnits()
    {
        _units = true;
        _processes.Setup(x => x.Units)
                  .Returns(
                      new LaunchUnits(
                          arguments => _apiStopped ? throw new TimeoutException("API stopped") : _systemctl.Run(arguments),
                          _systemctl.SpecDirectory
                      )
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

    protected void StopApi()
    {
        _apiStopped = true;
        _apiOccupancy.Stop();
    }

    protected async Task<RestartedApi> RestartAsync(Func<IReadOnlyList<ProcessCommandLineInfo>> enumerate = null)
    {
        var processes = new Mock<IProcessUtilities>();
        processes.Setup(x => x.FindProcessById(It.IsAny<int>())).Returns(Process.GetCurrentProcess());
        processes.Setup(x => x.GetProcessesWithCommandLine("arma3server")).Returns(enumerate ?? CommandLines);
        if (_units) processes.Setup(x => x.Units).Returns(_systemctl.Units);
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

    protected static Task RecoveryLoggedError(RestartedApi api) => WaitUntilAsync(() => Logged(api, nameof(IUksfLogger.LogError)));

    protected static Task RecoveryHoldsSurvivors(RestartedApi api) => WaitUntilAsync(() => Logged(api, nameof(IUksfLogger.LogWarning)));

    private static bool Logged(RestartedApi api, string method) =>
        api.Logger.Invocations.ToArray()
           .Any(x => x.Method.Name == method && (method != nameof(IUksfLogger.LogWarning) || x.Arguments[0] is string message && message.Contains("stays held"))
           );

    protected void ExpectBothTriggersRefused(RestartedApi api)
    {
        var launches = _devLauncher.Invocations.Count + _exportLauncher.Invocations.Count;
        DevRunTrigger(api).Should().NotBe(DevRunTriggerOutcome.Started);
        ExportTrigger(api).Should().NotBe(TriggerOutcome.Started);
        (_devLauncher.Invocations.Count + _exportLauncher.Invocations.Count).Should().Be(launches);
    }

    protected async Task ExpectRefusedUntilExit(RestartedApi api, params int[] survivors)
    {
        await RecoveryHoldsSurvivors(api);
        ExpectBothTriggersRefused(api);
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
