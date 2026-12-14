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

    private bool _readFailureLogged;
    private bool _enumerationFailureLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await SyntheticBackoff.UntilAsync(RecoverAsync, pollMs, stoppingToken);
        gate.Open();
    }

    private async Task<bool> RecoverAsync()
    {
        if (ReadOccupancy() is not { } records)
        {
            return false;
        }

        List<SyntheticRun> runs = [];
        foreach (var record in records)
        {
            if (FindByMarker(record.Marker) is not { } found)
            {
                return false;
            }

            var processes = record.Processes.Concat(found).DistinctBy(x => x.ProcessId);
            runs.Add(SyntheticRun.Recovered(record.RunId, processes, gate, processUtilities, logger, pollMs));
        }

        await Task.WhenAll(runs.Select(run => run.EndAsync(() => FailInterruptedAsync(run.RunId))));
        return true;
    }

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

    private List<TrackedProcess> FindByMarker(string marker)
    {
        if (string.IsNullOrEmpty(marker))
        {
            return [];
        }

        try
        {
            return processUtilities.GetProcessesWithCommandLine(ArmaProcessPrefix)
                                   .Where(x => x.CommandLine.Contains(marker, StringComparison.Ordinal))
                                   .Select(x => OwnedProcesses.Track(x.ProcessId) ?? new TrackedProcess(x.ProcessId, default))
                                   .ToList();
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
