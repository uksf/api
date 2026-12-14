using Microsoft.Extensions.Hosting;
using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Processes;

namespace UKSF.Api.ArmaServer.ScheduledActions;

public class DevRunRecoveryStartup(IProcessUtilities processUtilities, IDevRunsContext context, IUksfLogger logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var record in context.Get(x => x.Status == DevRunStatus.Running).ToList())
            {
                KillRecordedProcesses(record);
                await context.Update(record.Id, x => x.Status, DevRunStatus.FailedLaunch);
                await context.Update(record.Id, x => x.CompletedAt, DateTime.UtcNow);
                await context.Update(record.Id, x => x.FailureDetail, "API restart while running.");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void KillRecordedProcesses(DomainDevRun record)
    {
        foreach (var process in record.Processes)
        {
            try
            {
                if (processUtilities.KillOwned(process) is not null)
                {
                    logger.LogInfo($"DevRunRecovery: killed orphan PID {process.ProcessId}");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex);
            }
        }
    }
}
