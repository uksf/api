using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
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
            var now = DateTime.UtcNow;
            await devRuns.UpdateAllMatched(
                x => x.Status == DevRunStatus.Running,
                Builders<DomainDevRun>.Update.Set(x => x.Status, DevRunStatus.FailedLaunch)
                                      .Set(x => x.CompletedAt, now)
                                      .Set(x => x.FailureDetail, InterruptedDetail)
            );
            await exports.UpdateAllMatched(
                x => x.Status == GameDataExportStatus.Running,
                Builders<DomainGameDataExport>.Update.Set(x => x.Status, GameDataExportStatus.FailedLaunch)
                                              .Set(x => x.CompletedAt, now)
                                              .Set(x => x.FailureDetail, InterruptedDetail)
            );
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
