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
    private static readonly TimeSpan LeftoverAge = TimeSpan.FromMinutes(30);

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
        var now = clock.UtcNow();
        var current = gameServersContext.Get().ToList();
        foreach (var stalled in current.Where(server => StuckStopping(server, now)))
        {
            logger.LogWarning($"'{stalled.Name}' has been in stop phase {stalled.Status.StopPhase} for more than 30 minutes");
        }

        if (current.Any(server => server.Status.StopPhase != StopPhase.None && !StuckStopping(server, now)))
        {
            logger.LogInfo("Skipping running server cleanup while a server is stopping");
            return;
        }

        foreach (var launching in current.Where(server => LaunchStuck(server, now)))
        {
            try
            {
                await processManager.KillServerAsync(launching);
            }
            catch (Exception exception)
            {
                logger.LogError($"Failed to kill stuck launch '{launching.Name}' - ProcessId: {launching.ProcessId}\n{exception.GetCompleteString()}");
            }
        }

        var runningServers = current.Where(server => server.Status.Running && server.Status.StopPhase == StopPhase.None).ToList();
        if (runningServers.Any(server => server.Status.Players.Count > 0))
        {
            return;
        }

        foreach (var runningServer in runningServers)
        {
            if (gameServersContext.GetSingle(runningServer.Id) is null)
            {
                continue;
            }

            try
            {
                await processManager.StopIfIdleAsync(runningServer.Id);
            }
            catch (Exception exception)
            {
                logger.LogError(
                    $"Failed to stop running game server - Name: {runningServer.Name} - ProcessId: {runningServer.ProcessId}\n{exception.GetCompleteString()}"
                );
            }
        }
    }

    private static bool StuckStopping(DomainGameServer server, DateTime now) =>
        server.Status.StopPhase is StopPhase.Ending or StopPhase.Saving && OlderThan(server.Status.StopPhaseEnteredAt ?? server.Status.StopRequestedAt, now);

    private static bool LaunchStuck(DomainGameServer server, DateTime now) =>
        server.ProcessId is not null &&
        server.Status.Launching &&
        !server.Status.Running &&
        !StopPhaseWatchdog.MissionLoaded(server.Status) &&
        OlderThan(server.ProcessStartedAt, now);

    private static bool OlderThan(DateTime? started, DateTime now) => started is { } at && now > at && now - at > LeftoverAge;
}
