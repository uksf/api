using MongoDB.Driver;
using UKSF.Api.ArmaServer.Models.Persistence;
using UKSF.Api.ArmaServer.Services;

namespace UKSF.Api.ArmaServer.DataContext;

internal static class PersistenceSlotGuard
{
    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    internal static FilterDefinition<DomainPersistenceSession> Allowing(FilterDefinition<DomainPersistenceSession> write, int requestPort)
    {
        if (requestPort == 0)
        {
            return write;
        }

        var cutoff = DateTime.UtcNow.Subtract(Window);
        var notForeignRecent = Builders<DomainPersistenceSession>.Filter.Or(
            Builders<DomainPersistenceSession>.Filter.Exists(x => x.ServerPort, false),
            Builders<DomainPersistenceSession>.Filter.Eq(x => x.ServerPort, 0),
            Builders<DomainPersistenceSession>.Filter.Eq(x => x.ServerPort, requestPort),
            Builders<DomainPersistenceSession>.Filter.Lte(x => x.SavedAt, cutoff)
        );
        return Builders<DomainPersistenceSession>.Filter.And(write, notForeignRecent);
    }

    internal static void RefuseIfForeign(DomainPersistenceSession stored, string key, int requestPort)
    {
        if (stored is null || requestPort == 0 || stored.ServerPort == 0 || stored.ServerPort == requestPort)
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
