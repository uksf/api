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
        await WithCurrentServerAsync(
            requested.Id,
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

            var processes = actual.Select(processUtilities.TryOpen).Where(process => process is not null).ToList();
            await Task.WhenAll(processes.Select(KillProcessAndWaitAsync));
            foreach (var gameServer in current.Where(Tracked))
            {
                await ClearExitedAsync(gameServer);
            }

            return processes.Count;
        }
        finally
        {
            locks.ForEach(serverLock => serverLock.Release());
        }
    }

    private static IEnumerable<TrackedProcess> LiveProcessesOf(DomainGameServer server) => ProcessesOf(server).Where(Matches);

    private static bool Matches(TrackedProcess tracked) => OwnedProcesses.Probe(tracked) == OwnedProcessState.Matches;

    private static bool Exited(DomainGameServer server) => server.ProcessId is null || OwnedProcesses.Probe(server.ServerProcess) == OwnedProcessState.Gone;

    private async Task KillServerCoreAsync(DomainGameServer server)
    {
        if (server.ProcessId is { } processId && server.ProcessStartedAt is null && server.ProcessBootId is null && server.ProcessStartTicks is null)
        {
            logger.LogWarning(
                $"'{server.Name}' PID {processId} has no recorded identity, so it was not signalled and may still be running; its row is cleared"
            );
            await ResetServerToDeadAsync(server, push: false);
            return;
        }

        if (processUtilities.TryOpen(server.ServerProcess) is { } process)
        {
            await KillProcessAndWaitAsync(process);
        }

        if (!Exited(server))
        {
            logger.LogWarning($"'{server.Name}' (PID {server.ProcessId}) is not proven to have exited, so its process state is kept");
            return;
        }

        await KillHeadlessClientsAsync(server);
        await ResetServerToDeadAsync(server, push: false);
    }

    private Task KillHeadlessClientsAsync(DomainGameServer server) =>
        Task.WhenAll(server.HeadlessClients.Select(processUtilities.TryOpen).Where(process => process is not null).Select(KillProcessAndWaitAsync));

    private async Task ClearExitedAsync(DomainGameServer server)
    {
        if (Exited(server))
        {
            await ResetServerToDeadAsync(server, push: false);
        }
        else
        {
            await PruneExitedHeadlessClients(server);
        }
    }

    private async Task KillProcessAndWaitAsync(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            processUtilities.KillProcess(process);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException) { }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }
}
