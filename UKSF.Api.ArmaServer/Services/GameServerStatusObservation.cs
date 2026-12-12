using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

internal static class GameServerStatusObservation
{
    public static UpdateDefinition<DomainGameServer> Build(GameServerStatus status, IReadOnlySet<string> observed)
    {
        var updates = new List<UpdateDefinition<DomainGameServer>>
        {
            Builders<DomainGameServer>.Update.Set(x => x.Status.Running, status.Running),
            Builders<DomainGameServer>.Update.Set(x => x.Status.Launching, status.Launching),
            Builders<DomainGameServer>.Update.Set(x => x.Status.MaxPlayers, status.MaxPlayers)
        };

        if (observed.Contains("map"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.Map, status.Map));
        }

        if (observed.Contains("mission"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.Mission, status.Mission));
        }

        if (observed.Contains("players"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.Players, status.Players));
        }

        if (observed.Contains("uptime"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.Uptime, status.Uptime));
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.ParsedUptime, status.ParsedUptime));
        }

        if (observed.Contains("entityCount"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.EntityCount, status.EntityCount));
        }

        if (observed.Contains("aiCount"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.AiCount, status.AiCount));
        }

        if (observed.Contains("headlessClientCount"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.HeadlessClientCount, status.HeadlessClientCount));
        }

        if (observed.Contains("lastEventReceived"))
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.LastEventReceived, status.LastEventReceived));
        }

        if (observed.Contains("startedAt") && status.StartedAt is not null)
        {
            updates.Add(Builders<DomainGameServer>.Update.Set(x => x.Status.StartedAt, status.StartedAt));
        }

        return Builders<DomainGameServer>.Update.Combine(updates);
    }

    public static UpdateDefinition<DomainGameServer> HeadlessClients(List<TrackedProcess> clients) =>
        Builders<DomainGameServer>.Update.Set(x => x.HeadlessClients, clients);
}
