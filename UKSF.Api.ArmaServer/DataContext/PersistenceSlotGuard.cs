using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Services;

namespace UKSF.Api.ArmaServer.DataContext;

internal static class PersistenceSlotGuard
{
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    internal static FilterDefinition<DomainPersistenceSession> Allowing(FilterDefinition<DomainPersistenceSession> write, int requestPort, int stoppedPort)
    {
        var cutoff = DateTime.UtcNow.Subtract(Window);
        var notForeignRecent = Builders<DomainPersistenceSession>.Filter.Or(
            Builders<DomainPersistenceSession>.Filter.Exists(x => x.ServerPort, false),
            Builders<DomainPersistenceSession>.Filter.Eq(x => x.ServerPort, 0),
            Builders<DomainPersistenceSession>.Filter.Eq(x => x.ServerPort, requestPort),
            Builders<DomainPersistenceSession>.Filter.Eq(x => x.ServerPort, stoppedPort),
            Builders<DomainPersistenceSession>.Filter.Lte(x => x.SavedAt, cutoff)
        );
        return Builders<DomainPersistenceSession>.Filter.And(write, notForeignRecent);
    }

    internal static async Task<int> StoppedPort(
        IMongoDatabase database,
        DomainPersistenceSession stored,
        int requestPort,
        CancellationToken cancellationToken = default
    )
    {
        if (stored is null || stored.ServerPort == 0 || requestPort == 0 || stored.ServerPort == requestPort)
        {
            return 0;
        }

        var servers = await database.GetCollection<DomainGameServer>("gameServers").Find(x => x.ApiPort == stored.ServerPort).ToListAsync(cancellationToken);
        return servers.Count > 0 && servers.All(x => x.Status is not null && !x.Status.Running && !x.Status.Launching) ? stored.ServerPort : 0;
    }

    internal static void RefuseIfForeign(DomainPersistenceSession stored, string key, int requestPort, int stoppedPort)
    {
        if (stored is null || stored.ServerPort == 0 || stored.ServerPort == requestPort || stored.ServerPort == stoppedPort)
        {
            return;
        }

        if (stored.SavedAt <= DateTime.UtcNow.Subtract(Window))
        {
            return;
        }

        throw new PersistenceSlotConflictException($"persistence_save refused for key '{key}': stored port {stored.ServerPort}, request port {requestPort}");
    }
}
