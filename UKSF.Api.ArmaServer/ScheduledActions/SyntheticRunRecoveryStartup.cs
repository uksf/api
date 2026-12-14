using Microsoft.Extensions.Hosting;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.ScheduledActions;

public class SyntheticRunRecoveryStartup(
    IArmaSyntheticLaunchGate gate,
    ISyntheticOccupancyContext occupancy,
    IProcessUtilities processUtilities,
    IDevRunsContext devRuns,
    IGameDataExportsContext exports,
    IUksfLogger logger,
    int pollMs = 2000
) : BackgroundService
{
    private const string InterruptedDetail = "API restart while running.";
    private const string ArmaProcessPrefix = "arma3server";
    private static readonly string[] SyntheticMarkers = [DevRunLauncher.ProfilePrefix, GameDataExportProcessLauncher.ProfilePrefix];

    private bool _readFailureLogged;
    private bool _enumerationFailureLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await SyntheticBackoff.UntilAsync(RecoverAsync, pollMs, stoppingToken);
        gate.Open();
    }

    private async Task<bool> RecoverAsync()
    {
        if (ReadOccupancy() is not { } records || FindLiveSynthetic() is not { } live)
        {
            return false;
        }

        var runs = records.Select(record => SyntheticRun.Recovered(
                                      record.RunId,
                                      record.Processes.Concat(live.Processes.Where(x => Names(x.CommandLine, record.Marker)).Select(x => x.Process)).Distinct(),
                                      record.Units,
                                      gate,
                                      processUtilities,
                                      logger,
                                      pollMs
                                  )
                          )
                          .ToList();
        var recordedUnits = records.SelectMany(x => x.Units).ToHashSet();
        var unrecordedProcesses = live.Processes.Where(x => !records.Any(record => Names(x.CommandLine, record.Marker))).Select(x => x.Process).ToList();
        var unrecordedUnits = live.Units.Where(unit => !recordedUnits.Contains(unit)).ToList();
        if (unrecordedProcesses.Count > 0 || unrecordedUnits.Count > 0)
        {
            logger.LogWarning(
                $"Synthetic launches with no occupancy record are still live (PIDs {string.Join(", ", unrecordedProcesses.Select(x => x.ProcessId))}; units {string.Join(", ", unrecordedUnits)}); launches stay closed until they exit"
            );
            runs.Add(SyntheticRun.Recovered(Guid.NewGuid().ToString(), unrecordedProcesses, unrecordedUnits, gate, processUtilities, logger, pollMs));
        }

        await Task.WhenAll(runs.Select(run => run.EndAsync(() => FailInterruptedAsync(run.RunId))));
        return true;
    }

    private static bool Names(string commandLine, string marker) => !string.IsNullOrEmpty(marker) && commandLine.Contains(marker, StringComparison.Ordinal);

    private List<DomainSyntheticOccupancy> ReadOccupancy()
    {
        try
        {
            return occupancy.Get().ToList();
        }
        catch (Exception exception)
        {
            LogOnce(ref _readFailureLogged, exception);
            return null;
        }
    }

    private sealed record LiveProcess(TrackedProcess Process, string CommandLine);

    private sealed record LiveSynthetic(IReadOnlyList<LiveProcess> Processes, IReadOnlyList<string> Units);

    private LiveSynthetic FindLiveSynthetic()
    {
        try
        {
            var processes = processUtilities.GetProcessesWithCommandLine(ArmaProcessPrefix)
                                            .Where(x => SyntheticMarkers.Any(marker => Names(x.CommandLine, marker)))
                                            .Select(x => new LiveProcess(
                                                        OwnedProcesses.Track(x.ProcessId) ?? new TrackedProcess(x.ProcessId, default),
                                                        x.CommandLine
                                                    )
                                            )
                                            .ToList();
            return new LiveSynthetic(processes, processUtilities.Units?.RunningContaining(SyntheticMarkers) ?? []);
        }
        catch (Exception exception)
        {
            LogOnce(ref _enumerationFailureLogged, exception);
            return null;
        }
    }

    private void LogOnce(ref bool logged, Exception exception)
    {
        if (!logged)
        {
            logger.LogError(exception);
        }

        logged = true;
    }

    private async Task FailInterruptedAsync(string runId)
    {
        var devRun = devRuns.GetSingle(x => x.RunId == runId);
        if (devRun?.Status == DevRunStatus.Running)
        {
            await devRuns.Update(devRun.Id, x => x.Status, DevRunStatus.FailedLaunch);
            await devRuns.Update(devRun.Id, x => x.CompletedAt, DateTime.UtcNow);
            await devRuns.Update(devRun.Id, x => x.FailureDetail, InterruptedDetail);
        }

        var export = exports.GetSingle(x => x.RunId == runId);
        if (export?.Status == GameDataExportStatus.Running)
        {
            export.Status = GameDataExportStatus.FailedLaunch;
            export.CompletedAt = DateTime.UtcNow;
            export.FailureDetail = InterruptedDetail;
            await exports.Replace(export);
        }
    }
}
