using UKSF.Api.ArmaServer.Models;

namespace UKSF.Api.ArmaServer.Services;

public partial class GameServerProcessManager
{
    private async Task TryFinaliseKilledSessionAsync(string sessionId)
    {
        try
        {
            await missionStatsService.FinaliseKilledSessionAsync(sessionId);
        }
        catch (Exception ex)
        {
            logger.LogError($"Failed to finalise killed session '{sessionId}', proceeding with server cleanup", ex);
        }

        try
        {
            await missionSessionCaptureService.CaptureEndedAsync(sessionId);
        }
        catch (Exception ex)
        {
            logger.LogError($"Failed to capture mission completion for killed session '{sessionId}', proceeding with server cleanup", ex);
        }
    }

    internal Task MonitorTask { get; private set; } = Task.CompletedTask;

    public void EnsureMonitorRunning()
    {
        lock (_monitorLock)
        {
            if (_monitorRunning) return;
            _monitorRunning = true;
        }

        MonitorTask = Task.Run(MonitorLoop);
    }

    private int _publishedInstanceCount = -1;
    private static readonly TimeSpan MonitorRestartDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownResendInterval = TimeSpan.FromSeconds(15);

    private async Task MonitorLoop()
    {
        _publishedInstanceCount = -1;
        try
        {
            while (true)
            {
                var tracked = await MonitorTickAsync();
                if (tracked is null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5));
                    continue;
                }

                if (tracked.Count == 0)
                {
                    lock (_monitorLock)
                    {
                        if (!MonitorNeeded())
                        {
                            _monitorRunning = false;
                            return;
                        }
                    }

                    continue;
                }

                await Task.Delay(CalculateTickInterval(tracked));
            }
        }
        catch (Exception ex)
        {
            logger.LogError("Process monitor loop crashed unexpectedly, restarting", ex);
            await Task.Delay(MonitorRestartDelay);
            lock (_monitorLock)
            {
                _monitorRunning = false;
            }

            EnsureMonitorRunning();
        }
    }

    internal async Task<List<DomainGameServer>> MonitorTickAsync()
    {
        List<DomainGameServer> serversWithProcess;
        try
        {
            serversWithProcess = gameServersContext.Get().Where(Tracked).ToList();
        }
        catch (Exception ex)
        {
            logger.LogError("Process monitor failed to read server state, will retry next tick", ex);
            return null;
        }

        foreach (var server in serversWithProcess)
        {
            await CheckServer(server);
        }

        var snapshot = gameServersContext.Get().ToList();
        var instanceCount = CountInstances(snapshot);
        _knownInstanceCount = instanceCount;
        if (instanceCount != _publishedInstanceCount)
        {
            await serversHub.Clients.All.ReceiveInstanceCount(instanceCount);
            _publishedInstanceCount = instanceCount;
        }

        return snapshot.Where(Tracked).ToList();
    }

    internal async Task CheckServer(DomainGameServer snapshot)
    {
        try
        {
            await WithCurrentServerAsync(snapshot.Id, CheckCurrentServer, waitForLock: false);
        }
        catch (Exception ex)
        {
            logger.LogError($"Error checking server '{snapshot.Name}' (ProcessId: {snapshot.ProcessId})", ex);
        }
    }

    private async Task CheckCurrentServer(DomainGameServer server)
    {
        await PruneExitedHeadlessClients(server);
        if (server.ProcessId is null)
        {
            WarnIfHeadlessClientsOrphaned(server);
            return;
        }

        switch (OwnedProcesses.Probe(server.ServerProcess))
        {
            case OwnedProcessState.Gone:
                await HandleProcessGone(server);
                WarnIfHeadlessClientsOrphaned(server);
                return;
            case OwnedProcessState.Unknown: return;
        }

        var now = DateTime.UtcNow;
        if (StopPhaseWatchdog.WatchdogExceeded(server.Status, now) && _watchdogWarned.TryAdd(server.Id, true))
        {
            logger.LogWarning($"'{server.Name}' has not finished stopping (phase {server.Status.StopPhase}). Kill it from the servers page if it is stuck");
        }

        if (ShutdownUnacknowledged(server.Status) && now - _shutdownSentAt.GetValueOrDefault(server.Id) > ShutdownResendInterval)
        {
            logger.LogWarning($"'{server.Name}' has not acknowledged shutdown, sending it again");
            await SendShutdownCommandAsync(server);
        }
    }

    private void WarnIfHeadlessClientsOrphaned(DomainGameServer server)
    {
        if (server.HeadlessClients.Count == 0)
        {
            _orphanWarned.TryRemove(server.Id, out _);
            return;
        }

        if (_orphanWarned.TryAdd(server.Id, true))
        {
            var pids = string.Join(", ", server.HeadlessClients.Select(headlessClient => headlessClient.ProcessId));
            logger.LogWarning(
                $"'{server.Name}' has no dedicated server, but its headless clients are still running (PIDs {pids}). Use Kill on this server if they are not needed"
            );
        }
    }

    internal async Task PruneExitedHeadlessClients(DomainGameServer gameServer)
    {
        var alive = WithoutGone(gameServer.HeadlessClients);
        if (alive.Count == gameServer.HeadlessClients.Count)
        {
            return;
        }

        gameServer.HeadlessClients = alive;
        await gameServersContext.Update(gameServer.Id, GameServerUpdates.HeadlessClients(alive));
    }

    private async Task ResetServerToDeadAsync(DomainGameServer server, bool push)
    {
        var activeSessionId = server.Status.CurrentMissionSessionId;
        if (!string.IsNullOrEmpty(activeSessionId))
        {
            await TryFinaliseKilledSessionAsync(activeSessionId);
        }

        server.ProcessId = null;
        SetServerProcess(server, null);
        server.LaunchedBy = null;
        server.Status = new GameServerStatus();
        _shutdownSentAt.TryRemove(server.Id, out _);
        _shutdownCommand.TryRemove(server.Id, out _);
        _watchdogWarned.TryRemove(server.Id, out _);
        _orphanWarned.TryRemove(server.Id, out _);

        await gameServersContext.Update(server.Id, GameServerUpdates.ProcessState(server));

        if (push)
        {
            await PushServerUpdateAsync(server);
        }
    }

    private async Task HandleProcessGone(DomainGameServer server)
    {
        await ResetServerToDeadAsync(server, push: true);
        logger.LogInfo($"Process monitor detected server '{server.Name}' is offline");
    }

    private bool MonitorNeeded() => gameServersContext.Get().Any(Tracked);

    internal static bool Tracked(DomainGameServer server) => server.ProcessId is not null || server.HeadlessClients.Count > 0;

    private static TimeSpan CalculateTickInterval(List<DomainGameServer> servers)
    {
        var minInterval = TimeSpan.FromSeconds(30);
        foreach (var server in servers)
        {
            var interval = server.Status switch
            {
                { StopPhase: not StopPhase.None } => TimeSpan.FromSeconds(1),
                { Launching: true }               => TimeSpan.FromSeconds(2),
                _                                 => TimeSpan.FromSeconds(30)
            };

            if (interval < minInterval)
            {
                minInterval = interval;
            }
        }

        return minInterval;
    }
}
