using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private static IEnumerable<TrackedProcess> ProcessesOf(DomainGameServer server) =>
        server.HeadlessClients.Prepend(server.ServerProcess).Where(process => process is not null);

    private static bool PredatesProcess(DomainGameServer server, DateTime? enqueuedAt) =>
        enqueuedAt is { } sent && server.ProcessStartedAt is { } started && sent < started;
}
