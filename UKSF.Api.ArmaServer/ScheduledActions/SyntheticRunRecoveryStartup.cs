using Microsoft.Extensions.Hosting;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;

namespace UKSF.Api.ArmaServer.ScheduledActions;

public class SyntheticRunRecoveryStartup(
    IArmaSyntheticLaunchGate gate,
    IDevRunsContext devRuns,
    IGameDataExportsContext exports,
    IUksfLogger logger,
    int pollMs = 2000
) : BackgroundService
{
    private const string InterruptedDetail = "API restart while running.";

    private bool _failureLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate.Units is { } units)
        {
            await units.StopOwnAsync(pollMs, logger, "Interrupted synthetic run", stoppingToken);
        }

        await SyntheticBackoff.UntilAsync(FailInterruptedAsync, pollMs, stoppingToken);
        gate.Open();
    }

    private async Task<bool> FailInterruptedAsync()
    {
        try
        {
            foreach (var devRun in devRuns.Get(x => x.Status == DevRunStatus.Running).ToList())
            {
                await devRuns.Update(devRun.Id, x => x.Status, DevRunStatus.FailedLaunch);
                await devRuns.Update(devRun.Id, x => x.CompletedAt, DateTime.UtcNow);
                await devRuns.Update(devRun.Id, x => x.FailureDetail, InterruptedDetail);
            }

            foreach (var export in exports.Get(x => x.Status == GameDataExportStatus.Running).ToList())
            {
                export.Status = GameDataExportStatus.FailedLaunch;
                export.CompletedAt = DateTime.UtcNow;
                export.FailureDetail = InterruptedDetail;
                await exports.Replace(export);
            }

            return true;
        }
        catch (Exception exception)
        {
            if (!_failureLogged) logger.LogError(exception);
            _failureLogged = true;
            return false;
        }
    }
}
