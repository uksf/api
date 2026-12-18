using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

internal static class GameServerUpdates
{
    private static UpdateDefinitionBuilder<DomainGameServer> Update => Builders<DomainGameServer>.Update;

    public static UpdateDefinition<DomainGameServer> ProcessState(DomainGameServer server) =>
        Update.Set(x => x.ProcessId, server.ProcessId)
              .Set(x => x.ProcessStartedAt, server.ProcessStartedAt)
              .Set(x => x.ProcessBootId, server.ProcessBootId)
              .Set(x => x.ProcessStartTicks, server.ProcessStartTicks)
              .Set(x => x.HeadlessClients, server.HeadlessClients)
              .Set(x => x.LaunchedBy, server.LaunchedBy)
              .Set(x => x.Status, server.Status);

    public static UpdateDefinition<DomainGameServer> StopState(GameServerStatus status) =>
        Update.Set(x => x.Status.StopPhase, status.StopPhase)
              .Set(x => x.Status.StopRequestedAt, status.StopRequestedAt)
              .Set(x => x.Status.StopPhaseEnteredAt, status.StopPhaseEnteredAt)
              .Set(x => x.Status.KillAllowedAt, status.KillAllowedAt);

    public static UpdateDefinition<DomainGameServer> MissionSession(string sessionId) => Update.Set(x => x.Status.CurrentMissionSessionId, sessionId);

    public static UpdateDefinition<DomainGameServer> Lifecycle(DomainGameServer server) =>
        Update.Set(x => x.LifecycleGoal, server.LifecycleGoal)
              .Set(x => x.LifecycleGoalAt, server.LifecycleGoalAt)
              .Set(x => x.LifecyclePhase, server.LifecyclePhase)
              .Set(x => x.LifecyclePhaseAt, server.LifecyclePhaseAt)
              .Set(x => x.LifecycleEpoch, server.LifecycleEpoch)
              .Set(x => x.LifecyclePhases, server.LifecyclePhases)
              .Set(x => x.LifecycleProducers, server.LifecycleProducers);

    public static UpdateDefinition<DomainGameServer> MissionStart(string sessionId, DomainGameServer server) =>
        Update.Combine(MissionSession(sessionId), Lifecycle(server));

    public static UpdateDefinition<DomainGameServer> ProcessOffline(DomainGameServer server) => Update.Combine(ProcessState(server), Lifecycle(server));

    public static UpdateDefinition<DomainGameServer> HeadlessClients(List<TrackedProcess> clients) => Update.Set(x => x.HeadlessClients, clients);

    public static UpdateDefinition<DomainGameServer> Observed(GameServerStatus status, IReadOnlySet<string> observed)
    {
        var updates = new List<UpdateDefinition<DomainGameServer>>
        {
            Update.Set(x => x.Status.Running, status.Running),
            Update.Set(x => x.Status.Launching, status.Launching),
            Update.Set(x => x.Status.LastEventReceived, status.LastEventReceived)
        };
        if (observed.Contains("map")) updates.Add(Update.Set(x => x.Status.Map, status.Map));
        if (observed.Contains("mission")) updates.Add(Update.Set(x => x.Status.Mission, status.Mission));
        if (observed.Contains("players")) updates.Add(Update.Set(x => x.Status.Players, status.Players));
        if (observed.Contains("uptime")) updates.Add(Update.Set(x => x.Status.Uptime, status.Uptime).Set(x => x.Status.ParsedUptime, status.ParsedUptime));
        if (observed.Contains("entityCount")) updates.Add(Update.Set(x => x.Status.EntityCount, status.EntityCount));
        if (observed.Contains("aiCount")) updates.Add(Update.Set(x => x.Status.AiCount, status.AiCount));
        if (observed.Contains("headlessClientCount")) updates.Add(Update.Set(x => x.Status.HeadlessClientCount, status.HeadlessClientCount));
        if (observed.Contains("startedAt")) updates.Add(Update.Set(x => x.Status.StartedAt, status.StartedAt));
        return Update.Combine(updates);
    }
}
