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

        var now = clock.UtcNow();
        var current = gameServersContext.Get().ToList();
        foreach (var stuck in current)
        {
            if (StuckState(stuck, now) is { } state)
            {
                logger.LogWarning($"'{stuck.Name}' has been {state} for more than 30 minutes");
            }
        }

        if (current.Any(server => server.Status.StopPhase != StopPhase.None && !StuckStopping(server, now)))
        {
            logger.LogInfo("Skipping running server cleanup while a server is stopping");
            return;
        }

        foreach (var runningServer in current.Where(server => server.Status.Running && server.Status.StopPhase == StopPhase.None))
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

    private static string StuckState(DomainGameServer server, DateTime now)
    {
        var launching = server.Status.Launching && !server.Status.Running && OlderThan(server.ProcessStartedAt, now);
        var stopping = StuckStopping(server, now);
        if (launching && stopping)
        {
            return $"Launching and {server.Status.StopPhase}";
        }

        if (launching)
        {
            return "Launching";
        }

        return stopping ? server.Status.StopPhase.ToString() : null;
    }

    private static bool StuckStopping(DomainGameServer server, DateTime now) =>
        server.Status.StopPhase is StopPhase.Ending or StopPhase.Saving && OlderThan(server.Status.StopPhaseEnteredAt ?? server.Status.StopRequestedAt, now);

    private static bool OlderThan(DateTime? started, DateTime now) => started is { } at && now > at && now - at > LeftoverAge;
}
