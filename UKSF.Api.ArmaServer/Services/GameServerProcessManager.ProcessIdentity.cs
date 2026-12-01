using System.Diagnostics;
using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    internal static DateTime CanonicalStartTime(DateTime time) => OwnedProcesses.CanonicalStartTime(time);

    internal DateTime? StartTimeOf(Process process) => OwnedProcesses.StartTimeOf(process);

    internal TrackedProcess Track(int processId) => processUtilities.Track(processId);

    internal Process TryOpenOwnedProcess(TrackedProcess tracked) => processUtilities.TryOpen(tracked);

    private static IEnumerable<TrackedProcess> ProcessesOf(DomainGameServer server) =>
        server.HeadlessClients.Prepend(server.ServerProcess).Where(process => process is not null);

    private static bool PredatesProcess(DomainGameServer server, DateTime? enqueuedAt) =>
        enqueuedAt is { } sent && server.ProcessStartedAt is { } started && sent < started;
}
