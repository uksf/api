using UKSF.Api.ArmaServer.DataContext;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Services;
using UKSF.Api.Core;
using UKSF.Api.Core.Extensions;
using UKSF.Api.Core.ScheduledActions;
using UKSF.Api.Core.Services;

namespace UKSF.Api.ArmaServer.ScheduledActions;

public interface IActionCleanupRunningServers : ISelfCreatingScheduledAction;

public class ActionCleanupRunningServers(
    ISchedulerService schedulerService,
    IVariablesService variablesService,
    IClock clock,
    IUksfLogger logger,
    IGameServerProcessManager processManager,
    IGameServersContext gameServersContext
) : SelfCreatingScheduledAction(schedulerService, variablesService), IActionCleanupRunningServers
{
    private const string ActionName = nameof(ActionCleanupRunningServers);

    public override DateTime NextRun => NextRunAfter(clock.UtcNow());
    public override TimeSpan RunInterval => TimeSpan.FromDays(1);
    public override string Name => ActionName;

    public override DateTime NextRunAfter(DateTime previous) => clock.NextUkHourUtc(previous, 2);

    public override async Task Run(params object[] parameters)
    {
        if (processManager.GetInstanceCount() == 0)
        {
            return;
        }

        await processManager.GetAllServerStatusesAsync();
        var current = gameServersContext.Get().ToList();
        if (current.Any(x => x.Status.StopPhase != StopPhase.None))
        {
            logger.LogInfo("Skipping running server cleanup while a server is stopping");
            return;
        }

        var runningServers = current.Where(x => x.Status.Running).ToList();
        if (runningServers.Any(x => x.Status.Players.Count > 0))
        {
            return;
        }

        await KillOrphanedServersAsync(runningServers);
        await KillRemainingProcesses();
    }

    private async Task KillOrphanedServersAsync(List<DomainGameServer> runningServers)
    {
        var killedCount = 0;
        foreach (var runningServer in runningServers)
        {
            var fresh = gameServersContext.GetSingle(runningServer.Id);
            if (fresh is null || !fresh.Status.Running || fresh.Status.Players.Count > 0 || fresh.Status.StopPhase != StopPhase.None)
            {
                continue;
            }

            try
            {
                await processManager.KillServerAsync(fresh);
                killedCount++;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    $"Failed to kill running game server - Name: {runningServer.Name} - ProcessId: {runningServer.ProcessId}\n{exception.GetCompleteString()}"
                );
            }
        }

        if (killedCount > 0)
        {
            logger.LogInfo($"Killed {killedCount} leftover servers");
        }
    }

    private async Task KillRemainingProcesses()
    {
        try
        {
            var killedCount = await processManager.KillAllAsync();
            if (killedCount > 0)
            {
                logger.LogInfo($"Killed {killedCount} leftover tracked arma processes");
            }
        }
        catch (Exception exception)
        {
            logger.LogError($"Failed to kill arma processes\n{exception.GetCompleteString()}");
        }
    }
}
