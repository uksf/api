using System.ComponentModel;
using System.Diagnostics;
using UKSF.Api.ArmaServer.Models;
using UKSF.Api.Core.Exceptions;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private const string DataLossRefusal = "Killing now loses persistence data the API has not stored. Reload the page and confirm the kill";

    public async Task KillServerAsync(DomainGameServer requested, bool confirmDataLoss = false)
    {
        await WithRequestedProcessesAsync(
            requested,
            async server =>
            {
                if (StopPhaseWatchdog.SaveNotYetStored(server.Status) && !confirmDataLoss)
                {
                    throw new BadRequestException(DataLossRefusal);
                }

                await KillServerCoreAsync(server);
                await PushServerUpdateAsync(server);
            }
        );
    }

    public List<TrackedProcess> KillAllTargets() => gameServersContext.Get().SelectMany(LiveProcessesOf).ToList();

    public async Task<int> KillAllAsync(IReadOnlyCollection<TrackedProcess> confirmed, bool confirmDataLoss = false)
    {
        var gameServers = gameServersContext.Get().OrderBy(s => s.Id).ToList();
        var locks = new List<SemaphoreSlim>();
        try
        {
            foreach (var gameServer in gameServers)
            {
                var serverLock = GetServerLock(gameServer.Id);
                await serverLock.WaitAsync();
                locks.Add(serverLock);
            }

            var current = gameServersContext.Get().OrderBy(s => s.Id).ToList();
            if (!current.Select(s => s.Id).SequenceEqual(gameServers.Select(s => s.Id)))
            {
                throw new BadRequestException("The server list changed while preparing to kill all servers. Reload the page and try again");
            }

            var saving = current.Where(s => StopPhaseWatchdog.SaveNotYetStored(s.Status)).Select(s => s.Name).ToList();
            if (saving.Count > 0 && !confirmDataLoss)
            {
                throw new BadRequestException($"{string.Join(", ", saving)} still saving. {DataLossRefusal}");
            }

            var actual = current.SelectMany(LiveProcessesOf).ToHashSet();
            if (confirmed is null || !actual.SetEquals(confirmed))
            {
                throw new BadRequestException("The running Arma processes differ from the ones you confirmed. Reload the page and confirm again");
            }

            var signalled = await KillAndWaitAsync(actual);
            foreach (var gameServer in current)
            {
                await ReleaseSelectedAsync(gameServer, actual);
            }

            return signalled;
        }
        finally
        {
            locks.ForEach(serverLock => serverLock.Release());
        }
    }

    private static IEnumerable<TrackedProcess> LiveProcessesOf(DomainGameServer server) => ProcessesOf(server).Where(Matches);

    private static bool Matches(TrackedProcess tracked) => OwnedProcesses.Probe(tracked) == OwnedProcessState.Matches;

    private static bool Exited(DomainGameServer server) => server.ProcessId is null || Gone(server.ServerProcess);

    private async Task<bool> ClearUnidentifiedServerAsync(DomainGameServer server)
    {
        if (server.ProcessId is { } processId && server.ProcessStartedAt is null && server.ProcessBootId is null && server.ProcessStartTicks is null)
        {
            logger.LogWarning(
                $"'{server.Name}' PID {processId} has no recorded identity, so it was not signalled and may still be running; its row is cleared"
            );
            server.HeadlessClients = WithoutGone(server.HeadlessClients);
            await ResetServerToDeadAsync(server);
            return true;
        }

        return false;
    }

    private async Task KillServerCoreAsync(DomainGameServer server)
    {
        if (await ClearUnidentifiedServerAsync(server))
        {
            return;
        }

        await KillAndWaitAsync([server.ServerProcess]);
        if (!Exited(server))
        {
            logger.LogWarning($"'{server.Name}' (PID {server.ProcessId}) is not proven to have exited, so its process state is kept");
            return;
        }

        await KillAndWaitAsync(server.HeadlessClients);
        server.HeadlessClients = WithoutGone(server.HeadlessClients);
        await ResetServerToDeadAsync(server);
    }

    private async Task ReleaseSelectedAsync(DomainGameServer server, IReadOnlySet<TrackedProcess> selected)
    {
        var released = ProcessesOf(server).Where(selected.Contains).Where(Gone).ToHashSet();
        if (released.Count == 0)
        {
            return;
        }

        server.HeadlessClients = server.HeadlessClients.Where(headlessClient => !released.Contains(headlessClient)).ToList();
        if (server.ServerProcess is { } dedicated && released.Contains(dedicated))
        {
            await ResetServerToDeadAsync(server);
            return;
        }

        await gameServersContext.Update(server.Id, GameServerUpdates.HeadlessClients(server.HeadlessClients));
    }

    private static bool Gone(TrackedProcess tracked) => OwnedProcesses.Probe(tracked) == OwnedProcessState.Gone;

    private static List<TrackedProcess> WithoutGone(IEnumerable<TrackedProcess> processes) => processes.Where(tracked => !Gone(tracked)).ToList();

    private async Task<int> KillAndWaitAsync(IEnumerable<TrackedProcess> processes)
    {
        var signalled = await Task.WhenAll(processes.Where(tracked => tracked is not null).Select(KillAndWaitAsync));
        return signalled.Count(x => x);
    }

    private async Task<bool> KillAndWaitAsync(TrackedProcess tracked)
    {
        try
        {
            if (processUtilities.KillOwned(tracked) is not { } process)
            {
                return false;
            }

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            return true;
        }
        catch (TimeoutException)
        {
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            logger.LogWarning($"Signalling PID {tracked.ProcessId} failed: {exception.Message}");
            return false;
        }
    }
}
