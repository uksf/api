using Microsoft.Extensions.Hosting;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.ScheduledActions;

public class SyntheticRunRecoveryStartup(
    IArmaSyntheticLaunchGate gate,
    IProcessUtilities processUtilities,
    IDevRunsContext devRuns,
    IGameDataExportsContext exports,
    IUksfLogger logger,
    int pollMs = 2000
) : IHostedService
{
    private const string InterruptedDetail = "API restart while running.";

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var interruptedDevRuns = devRuns.Get(x => x.Status == DevRunStatus.Running).ToList();
            var interruptedExports = exports.Get(x => x.Status == GameDataExportStatus.Running).ToList();
            if (interruptedDevRuns.Count == 0 && interruptedExports.Count == 0)
            {
                return Task.CompletedTask;
            }

            var run = SyntheticRun.TryBegin("interrupted", gate, processUtilities, logger, pollMs, "Interrupted synthetic run");
            if (run is null)
            {
                logger.LogError(new InvalidOperationException("Synthetic launch slot was taken before interrupted runs were recovered"));
                return Task.CompletedTask;
            }

            run.Adopt(interruptedDevRuns.SelectMany(x => x.Processes).Concat(interruptedExports.SelectMany(x => x.Processes)));
            _ = run.EndAsync(() => FailInterruptedAsync(interruptedDevRuns, interruptedExports));
        }
        catch (Exception exception)
        {
            logger.LogError(exception);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task FailInterruptedAsync(IEnumerable<DomainDevRun> interruptedDevRuns, IEnumerable<DomainGameDataExport> interruptedExports)
    {
        foreach (var record in interruptedDevRuns)
        {
            await devRuns.Update(record.Id, x => x.Status, DevRunStatus.FailedLaunch);
            await devRuns.Update(record.Id, x => x.CompletedAt, DateTime.UtcNow);
            await devRuns.Update(record.Id, x => x.FailureDetail, InterruptedDetail);
        }

        foreach (var record in interruptedExports)
        {
            record.Status = GameDataExportStatus.FailedLaunch;
            record.CompletedAt = DateTime.UtcNow;
            record.FailureDetail = InterruptedDetail;
            await exports.Replace(record);
        }
    }
}
